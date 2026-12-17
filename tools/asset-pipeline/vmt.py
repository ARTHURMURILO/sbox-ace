"""Source 1 VMT parsing and VTF -> PNG conversion for the asset pipeline.

VMT files are Valve KeyValues text.  Only the standard VertexLitGeneric /
UnlitGeneric style materials used by ACE are needed; Patch materials are
resolved against the same materials tree.  VTF decoding uses no_vtf's library
API (installed separately; see requirements.txt).
"""
from __future__ import annotations

import math
import re
from dataclasses import dataclass, field
from pathlib import Path
from typing import Dict, List, Optional, Tuple

from s1model import cstr  # noqa: F401  (kept for symmetry / convenience)


class VmtError(Exception):
    pass


@dataclass
class Vmt:
    shader: str
    params: Dict[str, str] = field(default_factory=dict)
    source: Optional[str] = None

    def get(self, key: str, default: str = "") -> str:
        return self.params.get(key.lower(), default)


def tokenize(text: str) -> List[Tuple[str, str]]:
    """Yield (kind, value) with kind in {'str','word','{','}','[',']'}."""
    out: List[Tuple[str, str]] = []
    i = 0
    n = len(text)
    while i < n:
        c = text[i]
        if c in " \t\r\n":
            i += 1
            continue
        if c == "/" and i + 1 < n and text[i + 1] == "/":
            j = text.find("\n", i)
            i = n if j < 0 else j + 1
            continue
        if c == "/" and i + 1 < n and text[i + 1] == "*":
            j = text.find("*/", i + 2)
            i = n if j < 0 else j + 2
            continue
        if c == '"':
            i += 1
            buf = []
            while i < n and text[i] != '"':
                if text[i] == "\\" and i + 1 < n and text[i + 1] in ('"', "\\"):
                    buf.append(text[i + 1])
                    i += 2
                else:
                    # Source VMTs use literal backslashes in paths.
                    buf.append(text[i])
                    i += 1
            out.append(("str", "".join(buf)))
            i += 1
            continue
        if c in "{}[]":
            out.append((c, c))
            i += 1
            continue
        j = i
        while j < n and text[j] not in ' \t\r\n"{}[]':
            j += 1
        out.append(("word", text[i:j]))
        i = j
    return out


def _parse_pairs(tokens: List[Tuple[str, str]], pos: int, stop_at_brace: bool) -> Tuple[List[Tuple[str, object]], int]:
    pairs: List[Tuple[str, object]] = []
    while pos < len(tokens):
        kind, val = tokens[pos]
        if kind in ("}", "]"):
            # Some GMod-era VMTs close the block with ']' (typo tolerated by
            # the engine).  Accept either terminator inside a block.
            if stop_at_brace:
                return pairs, pos + 1
            if pairs:
                return pairs, pos
            raise VmtError("unexpected " + kind)
        if kind in ("{", "[", "]"):
            raise VmtError(f"unexpected {kind} where a key was expected")
        key = val
        pos += 1
        if pos >= len(tokens):
            raise VmtError(f"key {key!r} has no value")
        kind, val = tokens[pos]
        if kind == "{":
            pos += 1
            block, pos = _parse_pairs(tokens, pos, True)
            pairs.append((key, block))
        elif kind == "[":
            # vector value, collect until matching ]
            vals = []
            pos += 1
            while pos < len(tokens) and tokens[pos][0] != "]":
                vals.append(tokens[pos][1])
                pos += 1
            if pos < len(tokens):
                pos += 1
            pairs.append((key, "[" + " ".join(vals) + "]"))
        elif kind == "str" or kind == "word":
            # VMT values are a single token unless bracketed.  Do not absorb
            # following unquoted keys from the next line.
            pairs.append((key, val))
            pos += 1
        else:
            raise VmtError(f"unexpected token after key {key!r}")
    if stop_at_brace:
        raise VmtError("unterminated block")
    return pairs, pos


def parse_vmt_text(text: str) -> Tuple[str, Dict[str, object]]:
    tokens = tokenize(text)
    pairs, _ = _parse_pairs(tokens, 0, False)
    if not pairs:
        raise VmtError("empty VMT")
    shader, value = pairs[0]
    if not isinstance(value, list):
        raise VmtError("VMT does not start with a shader block")
    params: Dict[str, object] = {}
    for k, v in value:
        params[k.lower()] = v
    return shader, params


def resolve_material(root: Path, rel_without_ext: str) -> Optional[Path]:
    """Case-insensitive lookup for <rel>.vmt below root/materials."""
    rel = rel_without_ext.replace("\\", "/").lstrip("/")
    if rel.lower().startswith("materials/"):
        rel = rel[len("materials/") :]
    base = root / "materials"
    direct = base / (rel + ".vmt")
    if direct.exists():
        return direct
    return _material_index(root).get((rel + ".vmt").lower())


_INDEX_CACHE: Dict[Path, Dict[str, Path]] = {}


def _material_index(root: Path) -> Dict[str, Path]:
    key = root.resolve()
    cached = _INDEX_CACHE.get(key)
    if cached is not None:
        return cached
    idx: Dict[str, Path] = {}
    mats = key / "materials"
    if mats.is_dir():
        for p in mats.rglob("*"):
            if p.is_file():
                rel = p.relative_to(mats).as_posix().lower()
                if rel.endswith(".vmt") or rel.endswith(".vtf"):
                    idx[rel] = p
    _INDEX_CACHE[key] = idx
    return idx


def resolve_texture(root: Path, tex_without_ext: str) -> Optional[Path]:
    rel = tex_without_ext.replace("\\", "/").strip("/").lstrip("/")
    if rel.lower().startswith("materials/"):
        rel = rel[len("materials/") :]
    if not rel.lower().endswith(".vtf"):
        rel += ".vtf"
    return _material_index(root).get(rel.lower())


def load_vmt(root: Path, rel_without_ext: str, _depth: int = 0) -> Vmt:
    if _depth > 8:
        raise VmtError(f"VMT patch recursion too deep: {rel_without_ext}")
    path = resolve_material(root, rel_without_ext)
    if path is None:
        raise VmtError(f"VMT not found: {rel_without_ext}")
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except OSError as exc:
        raise VmtError(f"cannot read {path}: {exc}") from exc
    shader, params = parse_vmt_text(text)
    source_rel = path.relative_to(root / "materials").as_posix()
    if shader.lower() != "patch":
        return Vmt(shader=shader, params=params, source="materials/" + source_rel)
    include = str(params.get("include", ""))
    if not include:
        raise VmtError(f"Patch without include: {path}")
    base = load_vmt(root, include, _depth + 1)
    merged = dict(base.params)
    for key in ("replace", "insert"):
        block = params.get(key)
        if isinstance(block, list):
            for k, v in block:
                merged[str(k).lower()] = v
    return Vmt(shader=base.shader, params=merged, source="materials/" + source_rel)


def _enabled(value: Optional[str]) -> bool:
    """Source KeyValues truthiness: absent/0/false are off; any other value on."""
    if value is None:
        return False
    return str(value).strip().lower() not in ("", "0", "false", "no")


def _parse_float(value: Optional[str], default: Optional[float] = None) -> Optional[float]:
    if value is None:
        return default
    try:
        return float(str(value).strip().split()[0])
    except (ValueError, IndexError):
        return default


def phong_exponent_to_roughness(exponent: float) -> float:
    """Approximate GGX roughness from a Source Blinn-Phong exponent.

    Source's $phongexponent and the green channel of $phongexponenttexture
    store a specular exponent (0-255) where larger = tighter highlights.  The
    GGX/Blinn-Phong equivalence r = sqrt(2 / (E + 2)) gives a bounded
    roughness.  This is an approximation documented in asset-fidelity.md V2;
    it is not a GMod visual calibration.
    """
    e = max(0.0, float(exponent))
    return max(0.04, min(0.95, math.sqrt(2.0 / (e + 2.0))))


def to_vmat(material: Vmt, png_paths: Dict[str, str], missing: List[str], v2: bool = False, base_alpha: Optional[bool] = None) -> str:
    """Generate an s&box complex shader VMAT for a converted Source material.

    png_paths maps source VMT parameter names (lowercase, e.g. '$basetexture')
    to asset-relative PNG paths.  With ``v2=True`` (the opt-in --materials-v2
    mode) the material additionally uses Source phong-exponent roughness,
    alpha-test/additive modes, ambient-occlusion and self-illumination maps;
    the default V1 output remains byte-identical.

    ``base_alpha`` reports whether the converted ``$basetexture`` PNG actually
    carries a non-opaque alpha channel.  Source's ``$translucent 1`` on a
    texture without alpha is a no-op in GMod (the alpha reads as opaque), but
    the s&box complex shader would blend against an absent/zero alpha, making
    solid models look transparent.  Pass ``False`` to suppress the translucent
    flag in that case (the asset pipeline inspects the decoded PNG).
    """

    def tex(key: str, default: str) -> str:
        return png_paths.get(key, default)

    color = tex("$basetexture", "materials/default/default_color.tga")
    normal = tex("$bumpmap", "materials/default/default_normal.tga")
    rough = tex("$phongexponenttexture", "materials/default/default_rough.tga")
    rough_scale = 1.0
    ao = tex("$ao", "materials/default/default_ao.tga")
    if v2:
        if "$phongexponenttexture" in png_paths or "$roughness" in png_paths:
            # --materials-v2 converts the green-channel exponent map into a
            # real roughness texture (see convert_material).
            rough = tex("$roughness", tex("$phongexponenttexture", "materials/default/default_rough.tga"))
        else:
            exp = _parse_float(material.get("$phongexponent"))
            if exp is None and _enabled(material.get("$phong")):
                exp = 10.0  # Source's common default phong exponent
            if exp is not None:
                target = phong_exponent_to_roughness(exp)
                # The complex shader applies pow(default_rough=0.5, scale).
                rough_scale = max(0.0, min(2.0, -math.log(target, 2.0)))
        ao = tex("$ao", tex("$ambientocclusion", "materials/default/default_ao.tga"))

    # Source shading is not PBR.  A mild metalness for materials that ask for
    # envmap/phong keeps metal readable; this is intentionally conservative
    # and documented as an approximation in docs/reports/assets.md.
    metalness = 0.0
    if material.get("$envmap") or material.get("$phong") == "1":
        metalness = 0.25

    extra: List[str] = []
    if material.get("$nocull"):
        extra.append("\tF_RENDER_BACKFACES 1")
    if v2:
        additive = _enabled(material.get("$additive"))
        translucent = _enabled(material.get("$translucent")) or additive
        alphatest = _enabled(material.get("$alphatest"))
        if translucent and not missing and (base_alpha is not False or additive):
            # complex.shader uses the base texture alpha for translucency.
            extra.append("\tF_TRANSLUCENT 1")
            if additive:
                extra.append("\tF_ADDITIVE_BLEND 1")
        if alphatest and not translucent and not missing:
            extra.append("\tF_ALPHA_TEST 1")
            ref = _parse_float(material.get("$alphatestreference"), 0.5)
            extra.append(f'\tg_flAlphaTestReference "{ref:.3f}"')
        if _enabled(material.get("$selfillum")) and not missing:
            mask = png_paths.get("$selfillum") or png_paths.get("$basetexture")
            if mask:
                extra.append("\tF_SELF_ILLUM 1")
                extra.append(f'\tTextureSelfIllumMask "{mask}"')
    elif material.get("$translucent") and not missing and base_alpha is not False:
        # complex.shader uses the base texture alpha for translucency.
        extra.append("\tF_TRANSLUCENT 1")

    lines = [
        "// Generated by sbox-ace tools/asset-pipeline/s1convert.py. Do not edit by hand.",
        f'// Source material: {material.source or "?"}',
        "Layer0",
        "{",
        '\tshader "shaders/complex.shader"',
        "",
        "\t//---- Ambient Occlusion ----",
        '\tg_flAmbientOcclusionDirectDiffuse "0.000"',
        '\tg_flAmbientOcclusionDirectSpecular "0.000"',
        f'\tTextureAmbientOcclusion "{ao}"',
        "",
        "\t//---- Color ----",
        '\tg_flModelTintAmount "1.000"',
        '\tg_vColorTint "[1.000000 1.000000 1.000000 0.000000]"',
        f'\tTextureColor "{color}"',
        "",
        "\t//---- Fade ----",
        '\tg_flFadeExponent "1.000"',
        "",
        "\t//---- Fog ----",
        '\tg_bFogEnabled "1"',
        "",
        "\t//---- Metalness ----",
        f'\tg_flMetalness "{metalness:.3f}"',
        "",
        "\t//---- Normal ----",
        f'\tTextureNormal "{normal}"',
        "",
        "\t//---- Roughness ----",
        f'\tg_flRoughnessScaleFactor "{rough_scale:.3f}"',
        f'\tTextureRoughness "{rough}"',
        "",
        "\t//---- Texture Coordinates ----",
        '\tg_nScaleTexCoordUByModelScaleAxis "0"',
        '\tg_nScaleTexCoordVByModelScaleAxis "0"',
        '\tg_vTexCoordOffset "[0.000 0.000]"',
        '\tg_vTexCoordScale "[1.000 1.000]"',
        '\tg_vTexCoordScrollSpeed "[0.000 0.000]"',
    ]
    if extra:
        lines.append("")
        lines.extend(extra)
    lines.append("}")
    lines.append("")
    return "\n".join(lines)


def decode_vtf_to_png(vtf_path: Path, png_path: Path) -> bool:
    """Convert a VTF to PNG using no_vtf's decoder.  Returns True on success."""
    try:
        from no_vtf.vtf import VtfDecoder, VtfExtractor
        from PIL import Image
        import numpy as np
    except Exception as exc:  # noqa: BLE001 - optional dependency diagnostics
        raise RuntimeError(
            "no_vtf / Pillow / numpy not installed; run "
            "`python3 -m pip install -r tools/asset-pipeline/requirements.txt`"
        ) from exc

    textures = VtfExtractor()(Path(vtf_path))
    if not textures:
        return False
    # Base mipmap: the largest image, frame 0 / face 0.
    tex = max(textures, key=lambda t: t.width * t.height)
    img = VtfDecoder()(tex)
    arr = np.asarray(img.data())
    channels = img.channels
    mode = {"rgb": "RGB", "rgba": "RGBA", "l": "L", "la": "LA", "a": "L"}[channels]
    if arr.dtype != np.uint8:
        arr = np.clip(arr, 0, 1) * 255
        arr = arr.astype(np.uint8)
    out = Image.fromarray(arr, mode=mode)
    png_path.parent.mkdir(parents=True, exist_ok=True)
    out.save(png_path)
    return True


def decode_vtf_to_roughness_png(vtf_path: Path, png_path: Path) -> bool:
    """Derive an 8-bit roughness PNG from a Source $phongexponenttexture VTF.

    Source stores the phong exponent in the **green** channel (the alpha
    channel is typically an envmap mask; red/blue are unused or zero in the
    ACE assets sampled).  Convert exponent -> GGX roughness with
    phong_exponent_to_roughness() and save grayscale.  Returns False when no
    image can be decoded.
    """
    try:
        from no_vtf.vtf import VtfDecoder, VtfExtractor
        from PIL import Image
        import numpy as np
    except Exception as exc:  # noqa: BLE001
        raise RuntimeError(
            "no_vtf / Pillow / numpy not installed; run "
            "`python3 -m pip install -r tools/asset-pipeline/requirements.txt`"
        ) from exc
    textures = VtfExtractor()(Path(vtf_path))
    if not textures:
        return False
    tex = max(textures, key=lambda t: t.width * t.height)
    img = VtfDecoder()(tex)
    arr = np.asarray(img.data())
    if arr.dtype != np.uint8:
        arr = np.clip(arr, 0, 1) * 255
        arr = arr.astype(np.uint8)
    if arr.ndim == 2:
        exp = arr.astype(np.float32)
    elif arr.shape[-1] >= 2:
        # Green channel carries the phong exponent.
        exp = arr[..., 1].astype(np.float32)
    else:
        exp = arr[..., 0].astype(np.float32)
    rough = np.clip(np.sqrt(2.0 / (exp + 2.0)), 0.04, 0.95)
    out = Image.fromarray(np.rint(rough * 255.0).astype(np.uint8), mode="L")
    png_path.parent.mkdir(parents=True, exist_ok=True)
    out.save(png_path)
    return True


def material_output_rel(material_rel: str) -> str:
    rel = material_rel.replace("\\", "/").strip("/")
    return "materials/" + rel


def sanitize_asset_stem(name: str) -> str:
    name = re.sub(r"[^A-Za-z0-9_.\-]+", "_", name)
    return name or "unnamed"
