#!/usr/bin/env python3
"""Convert Source 1 / GMod models and materials to s&box assets.

This is the ACE asset pipeline.  It reads MDL, VVD and VTX files directly (no
GMod/MDL decompiler), writes ModelDoc VMDL + binary FBX meshes (flat via a
named-material OBJ, or --mesh-format fbx-skinned via a glTF skin; both through
the Assimp CLI), optionally emits Source attachments (bone-parented or the flat
model-space fallback), and converts VMT/VTF materials to VMAT/PNG with the
complex shader.

Usage:
    python3 s1convert.py --ace-root ../ArmoredCombatExtended --out ../packages/ace/Assets \
        models/autocannon/autocannon_20mm.mdl

Batch:
    python3 s1convert.py --ace-root ... --out ... --all --manifest out/manifest.json

The Source root must contain models/ and materials/.  Raw source assets are
never copied into the repository: this script writes only converted,
compiled-friendly source files under the output Assets tree.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Dict, Iterable, List, Optional, Tuple

sys.path.insert(0, str(Path(__file__).resolve().parent))

import vmt as vmtlib
from s1model import (
    Mdl,
    Vvd,
    attachment_origin_angles,
    euler_degrees,
    find_companion,
    read_vtx_for_mdl,
)
from gltf_export import attachment_model_matrix, write_gltf
from s1anim import read_clips

STATIC_PROP_FLAG = 0x10

# Assimp FBX axis handling for the flat route.  import_rotation stays on the
# VMDL for flat meshes, where the FBX importer's intrinsic cyclic map is
# cancelled by this rotation (task-25 live probe: autocannon bounds/bones match
# Source exactly).  For skinned animated meshes the VMDL import_rotation made
# the sequence take's root orientation 90 deg off from the corrected rest pose
# (task-27 diagnostic), so the same correction is baked into the glTF/FBX data
# instead and import_rotation is 0 there.
FBX_AXIS_FIX = (-90.0, 0.0, -90.0)
# Quaternion (x,y,z,w) of the axis correction Angles(-90,0,-90): point map
# (x,y,z) -> (y,z,x).  Applied by write_gltf to mesh, root bind pose, inverse
# bind matrices and root animation channels.
SKINNED_PRE_ROTATION = (-0.5, -0.5, -0.5, 0.5)


# ---------------------------------------------------------------------------
# helpers
# ---------------------------------------------------------------------------
def sanitize_bone_name(name: str, index: int) -> str:
	name = (name or "").strip()
	name = re.sub(r'["\\\r\n\t]', "_", name)
	# ModelDoc/FBX normalizes every character outside [A-Za-z0-9_] to "_" on
	# import (observed live: 'BGM-71E lod0' -> 'BGM_71E_lod0',
	# 'Prisoner_Pod_Inner.bone' -> 'Prisoner_Pod_Inner_bone',
	# 'ValveBiped.Bip01_R_Hand' -> 'ValveBiped_Bip01_R_Hand'). Emit the same
	# name in the glTF/FBX and in VMDL Attachment.parent_bone so bone-parented
	# attachments resolve; otherwise ModelDoc reports "Unknown bone" and fails
	# the whole model compile.
	name = re.sub(r"[^A-Za-z0-9_]+", "_", name)
	name = name.strip() or f"bone_{index}"
	if name[0].isdigit():
		name = "bone_" + name
	return name


def unique_names(names: List[str], prefix: str) -> List[str]:
    seen: Dict[str, int] = {}
    out = []
    for i, n in enumerate(names):
        base = n or f"{prefix}_{i}"
        key = base.lower()
        if key in seen:
            seen[key] += 1
            base = f"{base}_{seen[key]}"
        else:
            seen[key] = 0
        out.append(base)
    return out


def fmt(v: float) -> str:
    return f"{v:.6f}"


def fmt3(v: Tuple[float, float, float]) -> str:
    return " ".join(fmt(x) for x in v)


def escape(v: str) -> str:
    return (v or "").replace("\\", "\\\\").replace('"', '\\"')


# ---------------------------------------------------------------------------
# reporting
# ---------------------------------------------------------------------------
@dataclass
class MaterialReport:
    source: Optional[str]
    output: Optional[str] = None
    converted_textures: Dict[str, str] = field(default_factory=dict)
    missing_textures: List[str] = field(default_factory=list)
    flags: List[str] = field(default_factory=list)
    error: Optional[str] = None

    def as_dict(self) -> dict:
        return {
            "source": self.source,
            "output": self.output,
            "textures": self.converted_textures,
            "missing_textures": self.missing_textures,
            "flags": self.flags,
            "error": self.error,
        }


@dataclass
class ModelReport:
    source: str
    version: int
    vmdl: Optional[str] = None
    meshes: List[str] = field(default_factory=list)
    triangles: int = 0
    bodyparts: List[dict] = field(default_factory=list)
    attachments: int = 0
    attachment_names: List[str] = field(default_factory=list)
    skinned: bool = False
    animations: List[str] = field(default_factory=list)
    animation_details: List[dict] = field(default_factory=list)
    materials: List[str] = field(default_factory=list)
    missing_materials: List[str] = field(default_factory=list)
    warnings: List[str] = field(default_factory=list)
    error: Optional[str] = None

    def as_dict(self) -> dict:
        return self.__dict__.copy()


# ---------------------------------------------------------------------------
# material conversion
# ---------------------------------------------------------------------------
class MaterialConverter:
    def __init__(self, roots: List[Path], out_root: Path, verbose: bool = False, v2: bool = False):
        self.roots = roots
        self.out_root = out_root
        self.verbose = verbose
        self.v2 = v2
        self.cache: Dict[str, MaterialReport] = {}
        self.material_reports: Dict[str, MaterialReport] = {}

    def resolve_material(self, candidates: List[str]) -> Optional[Tuple[Path, Path, str]]:
        """Return (root, vmt_path, rel_without_ext) for the first existing candidate."""
        for root in self.roots:
            idx = vmtlib._material_index(root)
            for cand in candidates:
                rel = cand.replace("\\", "/").strip("/")
                if rel.lower().startswith("materials/"):
                    rel = rel[len("materials/") :]
                key = (rel + ".vmt").lower()
                p = idx.get(key)
                if p is not None:
                    return root, p, rel
                # Some models reference a texture name only.  Fall back to a
                # basename search constrained to the source tree.
        return None

    def resolve_texture(self, root: Path, tex: str) -> Optional[Path]:
        rel = (tex or "").replace("\\", "/").strip("/")
        if rel.lower().startswith("materials/"):
            rel = rel[len("materials/") :]
        if not rel:
            return None
        idx = vmtlib._material_index(root)
        p = idx.get((rel + ".vtf").lower())
        if p is not None:
            return p
        # Texture names may omit the folder when it is implied by the material.
        return None

    def convert_material(
        self, candidates: List[str]
    ) -> Tuple[Optional[str], MaterialReport]:
        """Convert one material.  Returns (vmat asset path or None, report)."""
        resolved = self.resolve_material(candidates)
        if resolved is None:
            key = "missing:" + candidates[0] if candidates else "missing:?"
            rep = MaterialReport(source=None, error="VMT not found")
            if key not in self.cache:
                self.cache[key] = rep
            return None, rep
        root, vmt_path, _rel = resolved
        rel = vmt_path.relative_to(root / "materials").with_suffix("").as_posix()
        key = str(vmt_path.resolve())
        if key in self.cache:
            rep = self.cache[key]
            return rep.output, rep
        rep = MaterialReport(source="materials/" + rel.replace("\\", "/") + ".vmt")
        self.cache[key] = rep
        try:
            material = vmtlib.load_vmt(root, rel)
        except Exception as exc:  # noqa: BLE001
            rep.error = str(exc)
            return None, rep

        # ---- textures -----------------------------------------------------
        png_paths: Dict[str, str] = {}
        tex_params: List[str] = ["$basetexture", "$bumpmap"]
        if self.v2:
            tex_params.extend(["$ao", "$ambientocclusion"])
            selfillum_spec = material.get("$selfillum")
            if selfillum_spec and selfillum_spec.strip().lower() not in ("0", "1"):
                tex_params.append("$selfillum")
        else:
            tex_params.append("$phongexponenttexture")
        for param in tex_params:
            val = material.get(param)
            if not val:
                continue
            if val.strip().lower() in ("env_cubemap", "env_cubemap_box", "env_cubemap_unlit", "0", "1"):
                continue
            # Some VMTs append options after the name separated by spaces.
            tex_name = val.split()[0] if " " in val.strip() else val
            vtf = self.resolve_texture(root, tex_name)
            if vtf is None:
                rep.missing_textures.append(val)
                continue
            rel_tex = vtf.relative_to(root / "materials").as_posix()
            png_rel = os.path.splitext(rel_tex)[0] + ".png"
            png_out = self.out_root / "materials" / png_rel
            asset_path = "materials/" + png_rel
            if not png_out.exists():
                try:
                    png_out.parent.mkdir(parents=True, exist_ok=True)
                    ok = vmtlib.decode_vtf_to_png(vtf, png_out)
                    if not ok:
                        rep.missing_textures.append(val)
                        continue
                except Exception as exc:  # noqa: BLE001
                    rep.error = f"VTF {vtf}: {exc}"
                    continue
            rep.converted_textures[param] = asset_path
            png_paths[param] = asset_path

        # V2: derive a real roughness map from the green channel of Source's
        # $phongexponenttexture (GGX approximation; see vmt.to_vmat).
        if self.v2:
            exp_val = material.get("$phongexponenttexture")
            if exp_val and exp_val.strip().lower() not in ("env_cubemap", "env_cubemap_box", "env_cubemap_unlit"):
                tex_name = exp_val.split()[0] if " " in exp_val.strip() else exp_val
                vtf = self.resolve_texture(root, tex_name)
                if vtf is None:
                    rep.missing_textures.append(exp_val)
                else:
                    rel_tex = vtf.relative_to(root / "materials").as_posix()
                    png_rel = os.path.splitext(rel_tex)[0] + "_rough.png"
                    png_out = self.out_root / "materials" / png_rel
                    asset_path = "materials/" + png_rel
                    try:
                        if not png_out.exists():
                            png_out.parent.mkdir(parents=True, exist_ok=True)
                            ok = vmtlib.decode_vtf_to_roughness_png(vtf, png_out)
                        else:
                            ok = True
                    except Exception as exc:  # noqa: BLE001
                        rep.error = f"roughness VTF {vtf}: {exc}"
                        ok = False
                    if ok:
                        rep.converted_textures["$roughness"] = asset_path
                        png_paths["$roughness"] = asset_path
                    else:
                        rep.missing_textures.append(exp_val)

        # ---- base-texture alpha -------------------------------------------
        # Source's $translucent is only meaningful when the base texture has a
        # real alpha channel; RGB-only VTFs read as opaque in GMod.  Suppress
        # F_TRANSLUCENT for those (tankgun_new sheets declare $translucent 1 on
        # RGB textures, which made the s&box models look transparent).
        base_alpha = None
        base_png = png_paths.get("$basetexture")
        if base_png:
            try:
                from PIL import Image as _PILImage
                _im = _PILImage.open(self.out_root / base_png)
                if "A" in _im.getbands():
                    base_alpha = _im.getchannel("A").getextrema()[0] < 250
                else:
                    base_alpha = False
            except Exception:
                base_alpha = None
        # ---- flags --------------------------------------------------------
        for flag_key in ("$translucent", "$additive", "$vertexalpha", "$vertexcolor", "$nocull", "$selfillum"):
            if material.get(flag_key):
                rep.flags.append(flag_key)
        if material.shader.lower() not in ("vertexlitgeneric", "unlitgeneric"):
            rep.flags.append("shader:" + material.shader)

        # ---- write vmat ---------------------------------------------------
        rel_out = os.path.splitext(rel)[0] + ".vmat"
        vmat_out = self.out_root / "materials" / rel_out
        vmat_out.parent.mkdir(parents=True, exist_ok=True)
        text = vmtlib.to_vmat(material, png_paths, rep.missing_textures, v2=self.v2, base_alpha=base_alpha)
        if not vmat_out.exists() or vmat_out.read_text(encoding="utf-8", errors="replace") != text:
            vmat_out.write_text(text, encoding="utf-8")
        rep.output = "materials/" + rel_out.replace("\\", "/")
        self.material_reports[rep.output] = rep
        return rep.output, rep

    def convert_missing_fallback(self, name: str) -> str:
        """Create a neutral fallback VMAT for an unresolved material name."""
        stem = re.sub(r"[^A-Za-z0-9_.\-]+", "_", name).strip("_") or "unknown"
        rel = f"ace_missing/{stem}.vmat"
        out = self.out_root / "materials" / rel
        out.parent.mkdir(parents=True, exist_ok=True)
        if not out.exists():
            material = vmtlib.Vmt(
                shader="VertexLitGeneric",
                params={"$basetexture": ""},
                source="sbox-ace fallback",
            )
            out.write_text(
                vmtlib.to_vmat(material, {}, []), encoding="utf-8"
            )
        return "materials/" + rel


# ---------------------------------------------------------------------------
# model conversion
# ---------------------------------------------------------------------------
class ModelConverter:
    def __init__(
        self,
        ace_root: Path,
        out_root: Path,
        materials: MaterialConverter,
        verbose: bool = False,
        mesh_format: str = "fbx",
        attachment_mode: str = "auto",
        axis_fix_override: Optional[Tuple[float, float, float]] = None,
        export_animations: bool = True,
        channel_mode: str = "varying",
        merge_skinned_meshes: bool = True,
        export_bodygroups: bool = False,
        rest_pose: str = "bind",
    ):
        self.ace_root = ace_root
        self.out_root = out_root
        self.materials = materials
        self.verbose = verbose
        self.mesh_format = mesh_format
        self.attachment_mode = attachment_mode
        self.axis_fix_override = axis_fix_override
        self.export_animations = export_animations
        self.channel_mode = channel_mode if channel_mode in ("all", "varying") else "varying"
        self.merge_skinned_meshes = merge_skinned_meshes
        self.export_bodygroups = export_bodygroups
        self.rest_pose = rest_pose if rest_pose in ("bind", "idle", "close") else "bind"

    def convert(self, rel: str) -> ModelReport:
        rel = rel.replace("\\", "/")
        src = self.ace_root / rel
        rep = ModelReport(source=rel, version=0)
        if not src.exists():
            rep.error = "source not found"
            return rep
        try:
            mdl_bytes = src.read_bytes()
            mdl = Mdl(mdl_bytes)
            rep.version = mdl.header.version
            vvd_path = find_companion(str(src), ".vvd")
            vtx_path = find_companion(str(src), ".vtx")
            if not vvd_path or not vtx_path:
                rep.error = "missing VVD or VTX companion"
                return rep
            vvd = Vvd(Path(vvd_path).read_bytes())
            vtx = read_vtx_for_mdl(mdl, vvd, vtx_path)
        except Exception as exc:  # noqa: BLE001
            rep.error = str(exc)
            return rep

        model_rel_dir = os.path.dirname(rel)
        out_dir = (self.out_root / model_rel_dir).resolve()
        out_dir.mkdir(parents=True, exist_ok=True)
        stem = os.path.splitext(os.path.basename(rel))[0]
        stem_safe = re.sub(r"[^A-Za-z0-9_.\-]+", "_", stem) or "model"

        bone_names = unique_names(
            [sanitize_bone_name(b.name, i) for i, b in enumerate(mdl.bones)], "bone"
        )
        is_static_flag = bool(mdl.header.flags & STATIC_PROP_FLAG)
        skinned_format = self.mesh_format in ("smd", "fbx-skinned")
        # Task-53: multi-bodypart models exported as several RenderMeshFiles
        # each carrying a full skeleton report Sequence.Duration=0 at runtime,
        # even in isolation.  Merge all default bodyparts into one skinned FBX
        # (one RenderMeshFile, one skeleton) for the fbx-skinned route; the
        # single-part autocannon output is unchanged.
        bodygroup_mode = self.export_bodygroups and self.mesh_format == "fbx-skinned" and not is_static_flag
        merged_skinned = (
            self.merge_skinned_meshes
            and self.mesh_format == "fbx-skinned"
            and not is_static_flag
            and not bodygroup_mode
        )

        clips = []
        rest_clip = None
        rest_frame = 0
        if self.mesh_format == "fbx-skinned" and self.export_animations and not is_static_flag:
            try:
                clips, clip_warnings = read_clips(mdl_bytes, mdl)
                rep.warnings.extend(clip_warnings)
                if self.rest_pose == "idle" and clips:
                    # Rest pose = idle frame 0 (display orientation for most gun
                    # models; see gltf_export rest_pose_clip).
                    rest_clip = next(
                        (c for c in clips if c.name.lower() == "idle"), clips[0]
                    )
                    rest_frame = 0
                elif self.rest_pose == "close" and clips:
                    # Rest pose = the pose GMod freezes at (end of the close/load
                    # take, falling back to the last idle frame).  The howitzer
                    # idle frame 0 has the breech parts collapsed at the origin;
                    # frame 1+ and the last load frame show them assembled with
                    # the breech closed.
                    load_clip = next(
                        (c for c in clips if c.name.lower() == "load"), None
                    )
                    rest_clip = load_clip or next(
                        (c for c in clips if c.name.lower() == "idle"), clips[0]
                    )
                    rest_frame = max(len(rest_clip.positions) - 1, 0)
                else:
                    rest_clip = None
                    rest_frame = 0
                rep.animations = [c.name for c in clips]
                rep.animation_details = [c.as_dict() for c in clips]
            except Exception as exc:  # noqa: BLE001
                rep.warnings.append(f"animation decode failed: {exc}")
                clips = []
        mode = self.attachment_mode
        if mode == "auto":
            mode = "source" if skinned_format and not is_static_flag else "none"
        if mode == "source" and (not skinned_format or is_static_flag):
            rep.warnings.append(
                "attachment mode 'source' needs a skeleton-bearing mesh and a non-static model; "
                f"mesh format {self.mesh_format!r} has no usable skeleton for this model -> attachments skipped"
            )
            mode = "none"
        attachments = []
        if mode in ("source", "model"):
            for a in mdl.attachments:
                name = re.sub(r"[^A-Za-z0-9_.\-]+", "_", a.name) or f"attachment_{a.index}"
                if mode == "source":
                    parent_bone = (
                        bone_names[a.bone]
                        if 0 <= a.bone < len(bone_names)
                        else (bone_names[0] if bone_names else "")
                    )
                    origin, angles = attachment_origin_angles(a.matrix)
                else:
                    # Model-space fallback for flat (non-skinned) FBX/OBJ: compose
                    # the attachment's bone-local matrix with the Source bone bind
                    # transforms, then parent the VMDL attachment to the model.
                    world = attachment_model_matrix(mdl, a)
                    flat = list(world[0, :4]) + list(world[1, :4]) + list(world[2, :4])
                    origin, angles = attachment_origin_angles(tuple(flat))
                    parent_bone = ""
                attachments.append(
                    {
                        "name": name,
                        "parent_bone": parent_bone,
                        "origin": origin,
                        "angles": angles,
                    }
                )
        if mode == "none" and mdl.attachments:
            rep.warnings.append(
                f"attachments not emitted (mesh format {self.mesh_format}, mode {self.attachment_mode}): "
                + ", ".join(a.name for a in mdl.attachments)
            )
        rep.attachments = len(attachments)
        rep.attachment_names = [a["name"] for a in attachments]

        render_meshes = []
        remaps: List[dict] = []
        materials_used: List[str] = []
        missing: List[str] = []
        tri_total = 0
        skinned_meshes = 0
        clips_emitted = False
        animation_fbx_asset = ""
        remap_from_seen: set = set()
        merged_parts: List[dict] = []
        bodygroup_meshes: List[dict] = []
        bodygroups: List[dict] = []

        # Non-bodygroup routes export model 0 of every body part (the default
        # visual).  --bodygroups exports every model of every body part as a
        # separate mesh node in one skinned FBX, selected by BodyGroupList and
        # RenderMeshFile.import_filter.
        for bp_i, bp in enumerate(mdl.bodyparts):
            if not bp.models:
                rep.bodyparts.append({"index": bp_i, "name": bp.name, "exported": None})
                continue
            model_indices = list(range(len(bp.models))) if bodygroup_mode else [0]
            default_tris = vtx.triangles.get((bp_i, 0), [])
            bp_record = {
                "index": bp_i,
                "name": bp.name,
                "model": bp.models[0].name,
                "triangles": len(default_tris),
                "exported": bool(default_tris),
            }
            if bodygroup_mode:
                bp_record["models"] = []

            for m_i in model_indices:
                model = bp.models[m_i]
                tris = vtx.triangles.get((bp_i, m_i), [])
                if bodygroup_mode:
                    bp_record["models"].append(
                        {
                            "index": m_i,
                            "model": model.name,
                            "triangles": len(tris),
                            "exported": bool(tris),
                        }
                    )
                if not tris:
                    continue

                # ---- resolve materials for this model's meshes -----------------
                used_materials: List[Tuple[int, str, str]] = []  # (material index, remap_from, smd name)
                for mesh in model.meshes:
                    mi = mesh.material
                    if mi < 0 or mi >= len(mdl.textures):
                        continue
                    if any(u[0] == mi for u in used_materials):
                        continue
                    tex = mdl.textures[mi]
                    smd_name = tex.name.replace("\\", "/").split("/")[-1]
                    if smd_name.lower().endswith(".vmt"):
                        smd_name = smd_name[:-4]
                    candidates = mdl.material_candidates(mi)
                    vmat_path, mrep = self.materials.convert_material(candidates)
                    if vmat_path is None:
                        missing.append(candidates[0] if candidates else tex.name)
                        vmat_path = self.materials.convert_missing_fallback(candidates[0] if candidates else tex.name)
                    materials_used.append(mrep.source or "")
                    used_materials.append((mi, smd_name, vmat_path))
                    if smd_name not in remap_from_seen:
                        remap_from_seen.add(smd_name)
                        remaps.append({"from": smd_name + ".vmat", "to": vmat_path})

                remap_by_mi = {mi: fam for mi, fam, _ in used_materials}

                if bodygroup_mode:
                    bodygroup_meshes.append(
                        {
                            "name": f"bp{bp_i}_m{m_i}",
                            "tris": tris,
                            "remap": remap_by_mi,
                            "bp_i": bp_i,
                            "m_i": m_i,
                        }
                    )
                    continue

                if merged_skinned:
                    # Defer the one merged skinned FBX until all default bodyparts
                    # are collected (single RenderMeshFile => legacy sequences play).
                    merged_parts.append(
                        {
                            "tris": tris,
                            "remap": remap_by_mi,
                            "base_name": f"{stem_safe}_bp{bp_i}_m0",
                            "mesh_name": f"bp{bp_i}_m0",
                        }
                    )
                    continue

                # ---- write mesh (FBX/OBJ/SMD) -----------------------------------
                base_name = f"{stem_safe}_bp{bp_i}_m0"
                asset_dir = model_rel_dir
                is_static = bool(mdl.header.flags & STATIC_PROP_FLAG)
                if self.mesh_format == "smd":
                    mesh_out = out_dir / (base_name + ".smd")
                    write_smd(
                        mesh_out, mdl, vvd, tris, bone_names, remap_by_mi, is_static=is_static
                    )
                    asset_mesh = "/".join(p for p in (asset_dir, base_name + ".smd") if p)
                elif self.mesh_format == "obj":
                    mesh_out = out_dir / (base_name + ".obj")
                    write_obj(mesh_out, mdl, vvd, tris, remap_by_mi, is_static=is_static)
                    asset_mesh = "/".join(p for p in (asset_dir, base_name + ".obj") if p)
                elif self.mesh_format == "fbx-skinned" and not is_static:
                    gltf_out = out_dir / (base_name + ".gltf.tmp")
                    fbx_out = out_dir / (base_name + ".fbx")
                    try:
                        write_gltf(
                            gltf_out,
                            mdl,
                            vvd,
                            tris,
                            bone_names,
                            remap_by_mi,
                            f"bp{bp_i}_m0",
                            is_static=False,
                            clips=clips if (clips and not clips_emitted) else None,
                            pre_rotation=SKINNED_PRE_ROTATION,
                            channel_mode=self.channel_mode,
                            rest_pose_clip=rest_clip,
                            rest_pose_frame=rest_frame,
                        )
                        convert_with_assimp(gltf_out, fbx_out)
                        gltf_out.unlink(missing_ok=True)
                    except Exception as exc:  # noqa: BLE001
                        rep.error = f"skinned glTF/FBX conversion failed for {base_name}: {exc}"
                        return rep
                    asset_mesh = "/".join(p for p in (asset_dir, base_name + ".fbx") if p)
                    skinned_meshes += 1
                    if clips:
                        clips_emitted = True
                        animation_fbx_asset = asset_mesh
                else:  # fbx via assimp (flat); static-prop models fall back here
                    if self.mesh_format == "fbx-skinned":
                        rep.warnings.append(
                            f"static-prop model: {base_name} uses the flat FBX path (skinned route skipped)"
                        )
                    obj_out = out_dir / (base_name + ".obj.tmp")
                    fbx_out = out_dir / (base_name + ".fbx")
                    try:
                        write_obj(obj_out, mdl, vvd, tris, remap_by_mi, is_static=is_static)
                        convert_obj_to_fbx(obj_out, fbx_out)
                        obj_out.unlink(missing_ok=True)
                    except Exception as exc:  # noqa: BLE001
                        rep.error = f"Assimp FBX conversion failed for {base_name}: {exc}"
                        return rep
                    asset_mesh = "/".join(p for p in (asset_dir, base_name + ".fbx") if p)
                render_meshes.append(
                    {
                        "name": f"bp{bp_i}_m0",
                        "filename": asset_mesh,
                    }
                )
                rep.meshes.append(asset_mesh)
                tri_total += len(tris)

            rep.bodyparts.append(bp_record)

        if merged_skinned and merged_parts:
            first = merged_parts[0]
            base_name = first["base_name"]
            mesh_name = "merged_m0" if len(merged_parts) > 1 else first["mesh_name"]
            all_tris = []
            all_remap = {}
            for part in merged_parts:
                all_tris.extend(part["tris"])
                all_remap.update(part["remap"])
            gltf_out = out_dir / (base_name + ".gltf.tmp")
            fbx_out = out_dir / (base_name + ".fbx")
            try:
                write_gltf(
                    gltf_out,
                    mdl,
                    vvd,
                    all_tris,
                    bone_names,
                    all_remap,
                    mesh_name,
                    is_static=False,
                    clips=clips,
                    pre_rotation=SKINNED_PRE_ROTATION,
                    channel_mode=self.channel_mode,
                    rest_pose_clip=rest_clip,
                    rest_pose_frame=rest_frame,
                )
                convert_with_assimp(gltf_out, fbx_out)
                gltf_out.unlink(missing_ok=True)
            except Exception as exc:  # noqa: BLE001
                rep.error = f"merged skinned glTF/FBX conversion failed for {base_name}: {exc}"
                return rep
            asset_mesh = "/".join(p for p in (model_rel_dir, base_name + ".fbx") if p)
            render_meshes.append({"name": mesh_name, "filename": asset_mesh})
            rep.meshes.append(asset_mesh)
            tri_total += len(all_tris)
            skinned_meshes += 1
            if clips:
                clips_emitted = True
                animation_fbx_asset = asset_mesh
            if len(merged_parts) > 1:
                rep.warnings.append(
                    f"merged {len(merged_parts)} default bodyparts into one skinned FBX ({base_name}.fbx)"
                )

        if bodygroup_mode and bodygroup_meshes:
            base_name = f"{stem_safe}_bg_m0"
            gltf_out = out_dir / (base_name + ".gltf.tmp")
            fbx_out = out_dir / (base_name + ".fbx")
            mesh_defs = [
                {"name": m["name"], "tris": m["tris"], "remap_by_mi": m["remap"]}
                for m in bodygroup_meshes
            ]
            try:
                write_gltf(
                    gltf_out,
                    mdl,
                    vvd,
                    [],
                    bone_names,
                    {},
                    "bodygroups",
                    is_static=False,
                    clips=clips,
                    pre_rotation=SKINNED_PRE_ROTATION,
                    channel_mode=self.channel_mode,
                    mesh_groups=mesh_defs,
                    rest_pose_clip=rest_clip,
                    rest_pose_frame=rest_frame,
                )
                convert_with_assimp(gltf_out, fbx_out)
                gltf_out.unlink(missing_ok=True)
            except Exception as exc:  # noqa: BLE001
                rep.error = f"bodygroup skinned glTF/FBX conversion failed for {base_name}: {exc}"
                return rep
            asset_mesh = "/".join(p for p in (model_rel_dir, base_name + ".fbx") if p)
            for m in bodygroup_meshes:
                render_meshes.append(
                    {
                        "name": m["name"],
                        "filename": asset_mesh,
                        "import_filter": {"exclude_by_default": True, "exception_list": [m["name"]]},
                    }
                )
            bg_lookup = {(m["bp_i"], m["m_i"]): m["name"] for m in bodygroup_meshes}
            for bp_i, bp in enumerate(mdl.bodyparts):
                choices = []
                for m_i in range(len(bp.models)):
                    nm = bg_lookup.get((bp_i, m_i))
                    choices.append({"meshes": [nm] if nm else []})
                bodygroups.append({"name": bp.name, "choices": choices})
            rep.meshes.append(asset_mesh)
            tri_total += sum(len(m["tris"]) for m in bodygroup_meshes)
            skinned_meshes += 1
            if clips:
                clips_emitted = True
                animation_fbx_asset = asset_mesh
            rep.warnings.append(
                f"bodygroups: one multi-mesh-node skinned FBX with {len(bodygroup_meshes)} mesh nodes / {len(bodygroups)} bodygroups"
            )

        rep.triangles = tri_total
        rep.skinned = skinned_meshes > 0
        rep.materials = sorted({m for m in materials_used if m})
        rep.missing_materials = sorted(set(missing))

        # Flat Assimp FBX needs import_rotation [-90,0,-90] to cancel the
        # importer's intrinsic axis map (task-25 live probe).  The skinned route
        # instead bakes that same rotation into the glTF/FBX data and uses
        # import_rotation 0: with a VMDL import_rotation on a skinned animated
        # model, the sequence take's root orientation was 90 deg off from the
        # corrected rest pose (task-27 scrub diagnostic: rootMaxAngle 90,
        # barrel delta 50.8 instead of 8.0).  With pre-rotated FBX +
        # import_rotation 0, rest matches Source and shoot scrubs give root
        # angle 0.03, barrel delta 8.02, revolver 90 deg.
        if self.axis_fix_override is not None:
            axis_fix = self.axis_fix_override
        elif self.mesh_format == "fbx-skinned":
            axis_fix = (0.0, 0.0, 0.0) if not is_static_flag else FBX_AXIS_FIX
        elif self.mesh_format == "fbx":
            axis_fix = FBX_AXIS_FIX
        elif self.mesh_format == "obj":
            axis_fix = (90.0, 0.0, 0.0)  # direct-OBJ reference mode is not validated
        else:
            axis_fix = (0.0, 0.0, 0.0)
        # ModelDoc does not turn FBX takes into sequences automatically: the
        # VMDL needs an AnimationList whose AnimFile entries name the FBX and
        # select the take index.  glTF wrote clips in list order, so the take
        # index is the clip's index in `clips` (idle=0, shoot=1, load=2 for the
        # autocannon).
        animation_entries = []
        if clips and clips_emitted and animation_fbx_asset:
            for take, clip in enumerate(clips):
                animation_entries.append(
                    {
                        "name": clip.name,
                        "looping": bool(clip.looping),
                        "source_filename": animation_fbx_asset,
                        "take": take,
                    }
                )
        vmdl_out = self.out_root / (os.path.splitext(rel)[0] + ".vmdl")
        vmdl_out.parent.mkdir(parents=True, exist_ok=True)
        vmdl_out.write_text(
            render_vmdl(
                render_meshes, remaps, attachments, axis_fix, animations=animation_entries,
                bodygroups=bodygroups,
            ),
            encoding="utf-8",
        )
        rep.vmdl = os.path.splitext(rel)[0] + ".vmdl"
        return rep


def convert_with_assimp(src_path: Path, fbx_path: Path) -> None:
    """Convert an OBJ/glTF mesh to binary FBX with the system Assimp CLI."""
    assimp = shutil.which("assimp") or "/usr/bin/assimp"
    if not Path(assimp).exists():
        raise RuntimeError("assimp CLI not found (install assimp or use --mesh-format obj)")
    proc = subprocess.run(
        [assimp, "export", str(src_path), str(fbx_path)],
        capture_output=True,
        text=True,
    )
    if proc.returncode != 0 or not fbx_path.exists() or fbx_path.stat().st_size == 0:
        raise RuntimeError((proc.stderr or proc.stdout or "assimp failed").strip()[-500:])


def convert_obj_to_fbx(obj_path: Path, fbx_path: Path) -> None:
    """Convert an OBJ to binary FBX with the system Assimp CLI.

    The current S&box ModelDoc build rejects SMD meshes ("Supported types:
    FBX, DMX, OBJ, VOX"), so OBJ->FBX is the distributable mesh path.  Assimp
    is an external build-time tool (present at /usr/bin/assimp on this
    machine); the OBJ intermediate is deleted after conversion.
    """
    assimp = shutil.which("assimp") or "/usr/bin/assimp"
    if not Path(assimp).exists():
        raise RuntimeError("assimp CLI not found (install assimp or use --mesh-format obj)")
    proc = subprocess.run(
        [assimp, "export", str(obj_path), str(fbx_path)],
        capture_output=True,
        text=True,
    )
    if proc.returncode != 0 or not fbx_path.exists() or fbx_path.stat().st_size == 0:
        raise RuntimeError((proc.stderr or proc.stdout or "assimp failed").strip()[-500:])


def write_obj(
    path: Path,
    mdl: Mdl,
    vvd: Vvd,
    tris,
    remap_by_mi: Dict[int, str],
    is_static: bool,
) -> None:
    """Write an OBJ mesh with one material group per SMD material name."""
    v_lines: List[str] = []
    vt_lines: List[str] = []
    vn_lines: List[str] = []
    face_blocks: List[Tuple[str, List[str]]] = []
    current_mat = None
    current_faces: List[str] = []
    corner = 0
    for tri in tris:
        mat_name = remap_by_mi.get(tri.material_index)
        if mat_name is None:
            mat_name = f"material_{tri.material_index}"
        if mat_name != current_mat:
            if current_mat is not None:
                face_blocks.append((current_mat, current_faces))
            current_mat = mat_name
            current_faces = []
        face: List[str] = []
        for vi in tri.indices:
            v = vvd.vertices[vi]
            x, y, z = v.position
            nx, ny, nz = v.normal
            if is_static:
                x, y, z = y, -x, z
                nx, ny, nz = ny, -nx, nz
            corner += 1
            v_lines.append(f"v {fmt(x)} {fmt(y)} {fmt(z)}")
            vt_lines.append(f"vt {fmt(v.uv[0])} {fmt(1.0 - v.uv[1])}")
            vn_lines.append(f"vn {fmt(nx)} {fmt(ny)} {fmt(nz)}")
            face.append(f"{corner}/{corner}/{corner}")
        current_faces.append("f " + " ".join(face))
    if current_mat is not None:
        face_blocks.append((current_mat, current_faces))

    with path.open("w", encoding="ascii", errors="replace") as f:
        f.write("# Generated by sbox-ace tools/asset-pipeline/s1convert.py\n")
        f.write(f"o {path.stem}\n")
        for line in v_lines:
            f.write(line + "\n")
        for line in vt_lines:
            f.write(line + "\n")
        for line in vn_lines:
            f.write(line + "\n")
        f.write("s off\n")
        for mat_name, faces in face_blocks:
            f.write(f"usemtl {mat_name}\n")
            for line in faces:
                f.write(line + "\n")
    # Assimp's OBJ importer takes material names from usemtl without needing
    # an .mtl file; the VMDL material group does the actual remapping.


def write_smd(
    path: Path,
    mdl: Mdl,
    vvd: Vvd,
    tris,
    bone_names: List[str],
    remap_by_mi: Dict[int, str],
    is_static: bool,
) -> None:
    lines: List[str] = []
    lines.append("version 1")
    lines.append("nodes")
    for i, bone in enumerate(mdl.bones):
        name = bone_names[i]
        lines.append(f'{i} "{escape(name)}" {bone.parent}')
    lines.append("end")
    lines.append("skeleton")
    lines.append("time 0")
    for i, bone in enumerate(mdl.bones):
        rot = euler_degrees(bone.rotation)
        lines.append(
            f"{i} {fmt(bone.position[0])} {fmt(bone.position[1])} {fmt(bone.position[2])} "
            f"{fmt(rot[0])} {fmt(rot[1])} {fmt(rot[2])}"
        )
    lines.append("end")
    lines.append("triangles")
    current_mat = None
    for tri in tris:
        mat_name = remap_by_mi.get(tri.material_index)
        if mat_name is None:
            mat_name = f"material_{tri.material}"
        if mat_name != current_mat:
            lines.append(str(mat_name))
            current_mat = mat_name
        for vi in tri.indices:
            v = vvd.vertices[vi]
            x, y, z = v.position
            nx, ny, nz = v.normal
            if is_static:
                x, y, z = y, -x, z
                nx, ny, nz = ny, -nx, nz
            count = v.bone_count
            if count <= 0:
                bones = [0]
                weights = [1.0]
            else:
                count = min(count, 3)
                bones = [v.bones[k] for k in range(count)]
                weights = [v.weights[k] for k in range(count)]
            parts = [
                "0",
                fmt(x),
                fmt(y),
                fmt(z),
                fmt(nx),
                fmt(ny),
                fmt(nz),
                fmt(v.uv[0]),
                fmt(1.0 - v.uv[1]),
                str(len(bones)),
            ]
            for b, w in zip(bones, weights):
                parts.append(str(b))
                parts.append(fmt(w))
            lines.append(" ".join(parts))
    lines.append("end")
    path.write_text("\n".join(lines) + "\n", encoding="ascii", errors="replace")


def render_vmdl(
    render_meshes: List[dict],
    remaps: List[dict],
    attachments: List[dict],
    import_rotation: Tuple[float, float, float] = (0.0, 0.0, 0.0),
    animations: Optional[List[dict]] = None,
    bodygroups: Optional[List[dict]] = None,
) -> str:
    ind = "\t"

    def vec(v):
        return "[ " + ", ".join(fmt(float(x)) for x in v) + " ]"

    L: List[str] = []
    L.append(
        "<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} "
        "format:modeldoc29:version{3cec427c-1b0e-4d48-a90a-0436f33a6041} -->"
    )
    L.append("{")
    L.append(f"{ind}rootNode = ")
    L.append(f"{ind}{{")
    L.append(f"{ind*2}_class = \"RootNode\"")
    L.append(f"{ind*2}children = ")
    L.append(f"{ind*2}[")
    # MaterialGroupList
    L.append(f"{ind*3}{{")
    L.append(f"{ind*4}_class = \"MaterialGroupList\"")
    L.append(f"{ind*4}children = ")
    L.append(f"{ind*4}[")
    L.append(f"{ind*5}{{")
    L.append(f"{ind*6}_class = \"DefaultMaterialGroup\"")
    if remaps:
        L.append(f"{ind*6}remaps = ")
        L.append(f"{ind*6}[")
        for r in remaps:
            L.append(f"{ind*7}{{")
            L.append(f'{ind*8}from = "{escape(r["from"])}"')
            L.append(f'{ind*8}to = "{escape(r["to"])}"')
            L.append(f"{ind*7}}},")
        L.append(f"{ind*6}]")
    else:
        L.append(f"{ind*6}remaps = [ ]")
    L.append(f"{ind*6}use_global_default = false")
    L.append(f'{ind*6}global_default_material = "materials/default.vmat"')
    L.append(f"{ind*5}}},")
    L.append(f"{ind*4}]")
    L.append(f"{ind*3}}},")
    # AttachmentList
    if attachments:
        L.append(f"{ind*3}{{")
        L.append(f"{ind*4}_class = \"AttachmentList\"")
        L.append(f"{ind*4}children = ")
        L.append(f"{ind*4}[")
        for a in attachments:
            L.append(f"{ind*5}{{")
            L.append(f"{ind*6}_class = \"Attachment\"")
            L.append(f'{ind*6}name = "{escape(a["name"])}"')
            L.append(f'{ind*6}parent_bone = "{escape(a["parent_bone"])}"')
            L.append(f'{ind*6}relative_origin = {vec(a["origin"])}')
            L.append(f'{ind*6}relative_angles = {vec(a["angles"])}')
            L.append(f'{ind*6}weight = 1.000000')
            L.append(f"{ind*6}ignore_rotation = false")
            L.append(f"{ind*5}}},")
        L.append(f"{ind*4}]")
        L.append(f"{ind*3}}},")
    # AnimationList: ModelDoc needs explicit AnimFile entries to turn FBX
    # takes into named sequences (the FBX's takes alone yielded
    # Model.AnimationCount == 0 in the task-27 live probe).
    if animations:
        L.append(f"{ind*3}{{")
        L.append(f"{ind*4}_class = \"AnimationList\"")
        L.append(f"{ind*4}children = ")
        L.append(f"{ind*4}[")
        for anim in animations:
            L.append(f"{ind*5}{{")
            L.append(f'{ind*6}_class = "AnimFile"')
            L.append(f'{ind*6}name = "{escape(anim["name"])}"')
            L.append(f'{ind*6}activity_name = ""')
            L.append(f"{ind*6}activity_weight = 1")
            L.append(f'{ind*6}weight_list_name = ""')
            L.append(f"{ind*6}fade_in_time = 0.2")
            L.append(f"{ind*6}fade_out_time = 0.2")
            L.append(f"{ind*6}looping = {'true' if anim.get('looping') else 'false'}")
            L.append(f"{ind*6}delta = false")
            L.append(f"{ind*6}worldSpace = false")
            L.append(f"{ind*6}hidden = false")
            L.append(f"{ind*6}anim_markup_ordered = false")
            L.append(f"{ind*6}disable_compression = false")
            L.append(f"{ind*6}disable_interpolation = false")
            L.append(f"{ind*6}enable_scale = false")
            L.append(f'{ind*6}source_filename = "{escape(anim["source_filename"])}"')
            L.append(f"{ind*6}start_frame = -1")
            L.append(f"{ind*6}end_frame = -1")
            L.append(f"{ind*6}framerate = -1.0")
            L.append(f"{ind*6}take = {int(anim['take'])}")
            L.append(f"{ind*6}reverse = false")
            L.append(f"{ind*5}}},")
        L.append(f"{ind*4}]")
        L.append(f'{ind*4}default_root_bone_name = ""')
        L.append(f"{ind*3}}},")
    # RenderMeshList
    L.append(f"{ind*3}{{")
    L.append(f"{ind*4}_class = \"RenderMeshList\"")
    L.append(f"{ind*4}children = ")
    L.append(f"{ind*4}[")
    for m in render_meshes:
        L.append(f"{ind*5}{{")
        L.append(f"{ind*6}_class = \"RenderMeshFile\"")
        L.append(f'{ind*6}name = "{escape(m["name"])}"')
        L.append(f'{ind*6}filename = "{escape(m["filename"])}"')
        L.append(f"{ind*6}import_translation = [ 0.0, 0.0, 0.0 ]")
        L.append(
            f"{ind*6}import_rotation = [ {fmt(import_rotation[0])}, "
            f"{fmt(import_rotation[1])}, {fmt(import_rotation[2])} ]"
        )
        L.append(f"{ind*6}import_scale = 1.0")
        L.append(f"{ind*6}align_origin_x_type = \"None\"")
        L.append(f"{ind*6}align_origin_y_type = \"None\"")
        L.append(f"{ind*6}align_origin_z_type = \"None\"")
        L.append(f"{ind*6}parent_bone = \"\"")
        imp = m.get("import_filter")
        L.append(f"{ind*6}import_filter = ")
        L.append(f"{ind*6}{{")
        if imp:
            L.append(f"{ind*7}exclude_by_default = true")
            exc = imp.get("exception_list", [])
            if exc:
                L.append(f"{ind*7}exception_list = ")
                L.append(f"{ind*7}[")
                for node in exc:
                    L.append(f'{ind*8}"{escape(node)}",')
                L.append(f"{ind*7}]")
            else:
                L.append(f"{ind*7}exception_list = [ ]")
        else:
            L.append(f"{ind*7}exclude_by_default = false")
            L.append(f"{ind*7}exception_list = [ ]")
        L.append(f"{ind*6}}}")
        L.append(f"{ind*5}}},")
    L.append(f"{ind*4}]")
    L.append(f"{ind*3}}},")
    if bodygroups:
        L.append(f"{ind*3}{{")
        L.append(f'{ind*4}_class = "BodyGroupList"')
        L.append(f"{ind*4}children = ")
        L.append(f"{ind*4}[")
        for bg in bodygroups:
            L.append(f"{ind*5}{{")
            L.append(f'{ind*6}_class = "BodyGroup"')
            L.append(f'{ind*6}name = "{escape(bg["name"])}"')
            L.append(f"{ind*6}children = ")
            L.append(f"{ind*6}[")
            for choice in bg.get("choices", []):
                meshes = choice.get("meshes", [])
                L.append(f"{ind*7}{{")
                L.append(f'{ind*8}_class = "BodyGroupChoice"')
                if meshes:
                    L.append(f"{ind*8}meshes = ")
                    L.append(f"{ind*8}[")
                    for nm in meshes:
                        L.append(f'{ind*9}"{escape(nm)}",')
                    L.append(f"{ind*8}]")
                else:
                    L.append(f"{ind*8}meshes = [ ]")
                L.append(f"{ind*7}}},")
            L.append(f"{ind*6}]")
            L.append(f"{ind*6}hidden_in_tools = false")
            L.append(f"{ind*5}}},")
        L.append(f"{ind*4}]")
        L.append(f"{ind*3}}},")
    L.append(f"{ind*2}]")
    L.append(f"{ind*2}model_archetype = \"\"")
    L.append(f"{ind*2}primary_associated_entity = \"\"")
    L.append(f"{ind*2}anim_graph_name = \"\"")
    L.append(f"{ind*2}base_model_name = \"\"")
    L.append(f"{ind}}}")
    L.append("}")
    L.append("")
    return "\n".join(L)


# ---------------------------------------------------------------------------
# CLI
# ---------------------------------------------------------------------------
def list_all_models(ace_root: Path) -> List[str]:
    out = []
    for p in sorted((ace_root / "models").rglob("*.mdl")):
        out.append(p.relative_to(ace_root).as_posix())
    return out


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ace-root", required=True, help="ACE source repo (models/ + materials/)")
    parser.add_argument("--out", required=True, help="output Assets directory")
    parser.add_argument("--extra-root", action="append", default=[], help="additional content root with materials/")
    parser.add_argument("--all", action="store_true", help="convert every models/**/*.mdl")
    parser.add_argument("--manifest", default="", help="write JSON manifest here")
    parser.add_argument("models", nargs="*", help="model paths relative to --ace-root")
    parser.add_argument("--quiet", action="store_true")
    parser.add_argument(
        "--mesh-format",
        choices=("fbx", "obj", "smd", "fbx-skinned"),
        default="fbx",
        help="geometry path: fbx (flat, default), obj (flat), smd (debug, rejected by current sbox), "
        "fbx-skinned (glTF skin+joints -> Assimp FBX, skeleton/bones)",
    )
    parser.add_argument(
        "--attach-mode",
        choices=("auto", "source", "model", "none"),
        default="auto",
        help="VMDL AttachmentList: auto = bone-parented for skinned meshes, none for flat; "
        "source = bone-relative (requires skeleton); model = model-space with empty parent_bone (flat fallback); none",
    )
    parser.add_argument(
        "--axis-fix",
        default="",
        help="optional 'pitch,yaw,roll' VMDL import_rotation override (experiments); empty uses the route default",
    )
    parser.add_argument(
        "--rest-pose",
        choices=["bind", "idle", "close"],
        default="bind",
        help="skeleton rest pose for the skinned route: bind keeps the Source bind pose (default); "
        "idle bakes the idle sequence's first frame as the rest pose; "
        "close bakes the last frame of the load sequence (the pose GMod freezes at; last idle "
        "frame if there is no load clip). Both rebase animations so playback is unchanged; "
        "use idle for normal gun models and close for the howitzers (their idle frame 0 "
        "has the breech parts collapsed at the origin)",
    )
    parser.add_argument(
        "--no-animations",
        action="store_true",
        help="do not export Source sequence clips on the fbx-skinned route (debug/reference compare)",
    )
    parser.add_argument(
        "--bodygroups",
        action="store_true",
        help="export every bodypart model as a separate mesh node in one skinned FBX + VMDL BodyGroupList "
        "(RenderMeshFile import_filter selects each node); enables longbarrel/bodygroup switching and muzzle2. "
        "Not compatible with --no-merge-skinned-meshes; only on the fbx-skinned route",
    )
    parser.add_argument(
        "--materials-v2",
        action="store_true",
        help="opt-in V2 material conversion: phong-exponent roughness (GGX approximation; derived roughness PNG for "
        "$phongexponenttexture), additive/alpha-test blend modes, AO and self-illumination maps; default V1 output unchanged",
    )
    parser.add_argument(
        "--no-merge-skinned-meshes",
        action="store_true",
        help="keep one RenderMeshFile/FBX per bodypart on fbx-skinned models (old behavior; multi-bodypart models currently report Sequence.Duration=0 at runtime and do not animate)",
    )
    parser.add_argument(
        "--anim-channels",
        choices=("varying", "all"),
        default="varying",
        help="skinned-route animation channels: varying = only channels whose values change across the clip "
        "(default; live-verified, keeps one constant fallback channel for a still clip); "
        "all = translation+rotation for every bone",
    )
    args = parser.parse_args(argv)
    axis_override = None
    if args.axis_fix:
        parts = [float(x) for x in args.axis_fix.replace(" ", ",").split(",") if x.strip() != ""]
        if len(parts) != 3:
            parser.error("--axis-fix needs three comma-separated degrees: pitch,yaw,roll")
        axis_override = (parts[0], parts[1], parts[2])

    ace_root = Path(args.ace_root).resolve()
    out_root = Path(args.out).resolve()
    roots = [ace_root] + [Path(r).resolve() for r in args.extra_root]
    models = args.models
    if args.all:
        models = list_all_models(ace_root)
    if not models:
        parser.error("no models given (pass paths or --all)")

    mc = MaterialConverter(roots, out_root, v2=args.materials_v2)
    conv = ModelConverter(
        ace_root,
        out_root,
        mc,
        mesh_format=args.mesh_format,
        attachment_mode=args.attach_mode,
        axis_fix_override=axis_override,
        export_animations=not args.no_animations,
        channel_mode=args.anim_channels,
        merge_skinned_meshes=not args.no_merge_skinned_meshes,
        export_bodygroups=args.bodygroups,
        rest_pose=args.rest_pose,
    )
    started = time.time()
    reports: List[ModelReport] = []
    ok = failed = 0
    for i, rel in enumerate(models, 1):
        rep = conv.convert(rel)
        reports.append(rep)
        if rep.error:
            failed += 1
            print(f"[{i}/{len(models)}] FAIL {rel}: {rep.error}", file=sys.stderr)
        else:
            ok += 1
            if not args.quiet:
                print(
                    f"[{i}/{len(models)}] ok   {rel}: {rep.triangles} tris, "
                    f"{len(rep.meshes)} meshes, {len(rep.missing_materials)} missing mats"
                    + (" -> " + ", ".join(rep.missing_materials) if rep.missing_materials else "")
                )

    elapsed = time.time() - started
    mat_reports = sorted(mc.material_reports.values(), key=lambda r: r.output or "")
    manifest = {
        "generator": "tools/asset-pipeline/s1convert.py",
        "ace_root": str(ace_root),
        "output_root": str(out_root),
        "generated_at": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
        "elapsed_seconds": round(elapsed, 2),
        "materials_version": 2 if args.materials_v2 else 1,
        "models_requested": len(models),
        "models_converted": ok,
        "models_failed": failed,
        "triangles": sum(r.triangles for r in reports),
        "materials": [m.as_dict() for m in mat_reports],
        "model_reports": [r.as_dict() for r in reports],
    }
    if args.manifest:
        mp = Path(args.manifest)
        mp.parent.mkdir(parents=True, exist_ok=True)
        mp.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(
        f"Converted {ok}/{len(models)} models, {sum(r.triangles for r in reports)} triangles, "
        f"{len(mat_reports)} materials in {elapsed:.1f}s; failed {failed}"
    )
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
