"""Minimal Source 1 MDL/VVD/VTX reader used by the ACE s&box asset pipeline.

Only what the converter needs is parsed: header fields, bones, attachments,
body parts/models/meshes, texture names and paths, VVD vertices, and VTX
triangles.  The file formats are public Valve formats; struct layouts follow
the Source SDK headers (studio.h, studioanim.h, studio_vtx.h) and were
cross-checked against the GMod models in the ACE repository.

No third-party converter code is included.  Formats are big-endian/little-
endian little-endian as used by x86 Source 1.
"""
from __future__ import annotations

import math
import os
import struct
from dataclasses import dataclass, field
from typing import List, Optional, Tuple

MDL_ID = b"IDST"
VVD_ID = b"IDSV"


class ParseError(Exception):
    pass


def cstr(data: bytes, base: int, off: int) -> str:
    """Read a NUL terminated ascii string at base+off."""
    if off <= 0 or base + off >= len(data):
        return ""
    end = data.find(b"\0", base + off)
    if end < 0:
        end = len(data)
    return data[base + off : end].decode("utf-8", "replace")


def cstr_abs(data: bytes, off: int) -> str:
    if off <= 0 or off >= len(data):
        return ""
    end = data.find(b"\0", off)
    if end < 0:
        end = len(data)
    return data[off:end].decode("utf-8", "replace")


@dataclass
class Bone:
    index: int
    name: str
    parent: int
    position: Tuple[float, float, float]
    rotation: Tuple[float, float, float]  # Euler radians (Source local pose)
    flags: int = 0
    quaternion: Tuple[float, float, float, float] = (0.0, 0.0, 0.0, 1.0)  # Source local pose (x,y,z,w)


@dataclass
class Attachment:
    index: int
    name: str
    bone: int
    matrix: Tuple[float, ...]


@dataclass
class Mesh:
    index: int
    material: int
    vertex_offset: int
    vertex_count: int


@dataclass
class Model:
    index: int
    name: str
    vertex_count: int
    meshes: List[Mesh] = field(default_factory=list)


@dataclass
class BodyPart:
    index: int
    name: str
    models: List[Model] = field(default_factory=list)


@dataclass
class Texture:
    index: int
    name: str
    path: str  # <texture dir>/<name>, forward slashes


@dataclass
class Sequence:
    index: int
    name: str
    activity: str = ""


@dataclass
class Header:
    version: int
    checksum: int
    name: str
    flags: int
    hull_min: Tuple[float, float, float]
    hull_max: Tuple[float, float, float]


class Mdl:
    def __init__(self, data: bytes):
        self.data = data
        if len(data) < 244 or data[:4] != MDL_ID:
            raise ParseError("not a MDL file (bad magic or too small)")
        version, checksum = struct.unpack_from("<ii", data, 4)
        self.header = Header(
            version=version,
            checksum=checksum,
            name=data[12:76].split(b"\0")[0].decode("ascii", "replace"),
            flags=struct.unpack_from("<i", data, 152)[0],
            hull_min=struct.unpack_from("<3f", data, 104),
            hull_max=struct.unpack_from("<3f", data, 116),
        )
        (self.bone_count, self.bone_offset) = struct.unpack_from("<ii", data, 156)
        (self.texture_count, self.texture_offset) = struct.unpack_from("<ii", data, 204)
        (self.texture_dir_count, self.texture_dir_offset) = struct.unpack_from("<ii", data, 212)
        (self.bodypart_count, self.bodypart_offset) = struct.unpack_from("<ii", data, 232)
        (self.attachment_count, self.attachment_offset) = struct.unpack_from("<ii", data, 240)
        (self.animation_count, self.animation_offset) = struct.unpack_from("<ii", data, 180)
        (self.sequence_count, self.sequence_offset) = struct.unpack_from("<ii", data, 188)
        self.texture_dirs = self._read_texture_dirs()
        self.textures = self._read_textures()
        self.bones = self._read_bones()
        self.attachments = self._read_attachments()
        self.bodyparts = self._read_bodyparts()
        self.sequences = self._read_sequences()

    # -- header tables ---------------------------------------------------
    def _read_texture_dirs(self) -> List[str]:
        out = []
        for i in range(self.texture_dir_count):
            pos = self.texture_dir_offset + i * 4
            if pos + 4 > len(self.data):
                break
            off = struct.unpack_from("<i", self.data, pos)[0]
            out.append(cstr_abs(self.data, off).replace("\\", "/").strip("/"))
        return out

    def _read_textures(self) -> List[Texture]:
        out: List[Texture] = []
        for i in range(self.texture_count):
            base = self.texture_offset + i * 64
            if base + 4 > len(self.data):
                break
            nameoff = struct.unpack_from("<i", self.data, base)[0]
            name = cstr(self.data, base, nameoff).replace("\\", "/").strip("/")
            # A texture does not store its own directory index.  The complete
            # material path is the first texture directory that yields an
            # existing asset (see resolve_texture_path); keep the name here and
            # store a best-effort combined path for models with one directory.
            path = name
            if len(self.texture_dirs) == 1:
                path = (self.texture_dirs[0] + "/" + name).strip("/")
            out.append(Texture(index=i, name=name, path=path))
        return out

    def _read_bones(self) -> List[Bone]:
        out: List[Bone] = []
        for i in range(self.bone_count):
            base = self.bone_offset + i * 216
            if base + 216 > len(self.data):
                break
            nameoff, parent = struct.unpack_from("<ii", self.data, base)
            pos = struct.unpack_from("<3f", self.data, base + 32)
            # quaternion at +44, euler rotation at +60 (radians)
            quat = struct.unpack_from("<4f", self.data, base + 44)
            euler = struct.unpack_from("<3f", self.data, base + 60)
            flags = struct.unpack_from("<i", self.data, base + 164)[0]
            out.append(
                Bone(
                    index=i,
                    name=cstr(self.data, base, nameoff),
                    parent=parent,
                    position=pos,
                    rotation=euler,
                    flags=flags,
                    quaternion=quat,
                )
            )
        return out

    def _read_attachments(self) -> List[Attachment]:
        out: List[Attachment] = []
        for i in range(self.attachment_count):
            base = self.attachment_offset + i * 92
            if base + 92 > len(self.data):
                break
            nameoff = struct.unpack_from("<i", self.data, base)[0]
            local_bone = struct.unpack_from("<i", self.data, base + 8)[0]
            matrix = struct.unpack_from("<12f", self.data, base + 12)
            out.append(
                Attachment(
                    index=i,
                    name=cstr(self.data, base, nameoff),
                    bone=local_bone,
                    matrix=matrix,
                )
            )
        return out

    def _read_bodyparts(self) -> List[BodyPart]:
        out: List[BodyPart] = []
        for i in range(self.bodypart_count):
            base = self.bodypart_offset + i * 16
            if base + 16 > len(self.data):
                break
            nameoff, model_count, _base, model_offset = struct.unpack_from("<iiii", self.data, base)
            bp = BodyPart(index=i, name=cstr(self.data, base, nameoff))
            models_base = base + model_offset
            for j in range(model_count):
                mbase = models_base + j * 148
                if mbase + 148 > len(self.data):
                    break
                name = self.data[mbase : mbase + 64].split(b"\0")[0].decode("ascii", "replace")
                (mesh_count, mesh_offset) = struct.unpack_from("<ii", self.data, mbase + 72)
                (vertex_count, _vertex_index) = struct.unpack_from("<ii", self.data, mbase + 80)
                model = Model(index=j, name=name, vertex_count=vertex_count)
                meshes_base = mbase + mesh_offset
                for k in range(mesh_count):
                    obase = meshes_base + k * 116
                    if obase + 116 > len(self.data):
                        break
                    material, _model_offset, vcount, voffset = struct.unpack_from(
                        "<iiii", self.data, obase
                    )
                    model.meshes.append(
                        Mesh(index=k, material=material, vertex_offset=voffset, vertex_count=vcount)
                    )
                bp.models.append(model)
            out.append(bp)
        return out

    def _read_sequences(self) -> List["Sequence"]:
        """Read sequence labels. mstudioseqdesc_t is 212 bytes for Source 2013 v48."""
        out: List["Sequence"] = []
        if self.sequence_count <= 0 or self.sequence_offset <= 0:
            return out
        # ACE gun models are v48/v44; the v48 212-byte layout was verified against
        # autocannon_20mm / tankgun_100mm / machinegun_762mm (idle, shoot, load/newmag).
        size = 212
        for i in range(self.sequence_count):
            base = self.sequence_offset + i * size
            if base + 12 > len(self.data):
                break
            label_off = struct.unpack_from("<i", self.data, base + 4)[0]
            activity_off = struct.unpack_from("<i", self.data, base + 8)[0]
            out.append(
                Sequence(
                    index=i,
                    name=cstr(self.data, base, label_off),
                    activity=cstr(self.data, base, activity_off),
                )
            )
        return out

    # -- helpers ----------------------------------------------------------
    def material_candidates(self, texture_index: int) -> List[str]:
        """Candidate material paths (without extension) for a texture index."""
        if texture_index < 0 or texture_index >= len(self.textures):
            return []
        tex = self.textures[texture_index]
        out: List[str] = []
        for d in self.texture_dirs or [""]:
            rel = (d + "/" + tex.name).strip("/")
            if rel and rel not in out:
                out.append(rel)
        if tex.name not in out:
            out.append(tex.name)
        return out

    @property
    def interesting_dirs(self) -> List[str]:
        return list(dict.fromkeys(d for d in self.texture_dirs if d))


@dataclass
class VvdHeader:
    version: int
    checksum: int
    lod_count: int
    lod_vertex_counts: Tuple[int, ...]
    fixup_count: int


@dataclass
class VvdVertex:
    weights: Tuple[float, float, float]
    bones: Tuple[int, int, int]
    bone_count: int
    position: Tuple[float, float, float]
    normal: Tuple[float, float, float]
    uv: Tuple[float, float]


class Vvd:
    def __init__(self, data: bytes):
        if len(data) < 64 or data[:4] != VVD_ID:
            raise ParseError("not a VVD file")
        version, checksum, lod_count = struct.unpack_from("<iii", data, 4)
        lod_counts = struct.unpack_from("<8i", data, 16)
        (fixup_count, fixup_off, vertex_off, tangent_off) = struct.unpack_from("<iiii", data, 48)
        self.header = VvdHeader(
            version=version,
            checksum=checksum,
            lod_count=lod_count,
            lod_vertex_counts=lod_counts,
            fixup_count=fixup_count,
        )
        self.fixup_off = fixup_off
        self.vertex_off = vertex_off
        self.tangent_off = tangent_off
        n = lod_counts[0] if lod_count > 0 else 0
        if vertex_off <= 0 or vertex_off + n * 48 > len(data):
            raise ParseError("VVD vertex table out of range")
        self.vertices: List[VvdVertex] = []
        for i in range(n):
            base = vertex_off + i * 48
            w = struct.unpack_from("<3f", data, base)
            b0, b1, b2, bcount = struct.unpack_from("<4B", data, base + 12)
            pos = struct.unpack_from("<3f", data, base + 16)
            normal = struct.unpack_from("<3f", data, base + 28)
            uv = struct.unpack_from("<2f", data, base + 40)
            self.vertices.append(
                VvdVertex(
                    weights=(w[0], w[1], w[2]),
                    bones=(b0, b1, b2),
                    bone_count=bcount,
                    position=pos,
                    normal=normal,
                    uv=uv,
                )
            )


@dataclass
class VtxTriangle:
    material_index: int
    indices: Tuple[int, int, int]  # VVD vertex indices (already offset)


class Vtx:
    """Reads LOD0 triangles from a .vtx file and resolves them to VVD indices."""

    def __init__(self, mdl: Mdl, vvd: Vvd, data: bytes, has_topology: bool):
        if len(data) < 32:
            raise ParseError("VTX too small")
        version, _cache, _maxbonesstrip, _maxbonestri = struct.unpack_from("<iiHH", data, 0)
        _maxbonesvert = struct.unpack_from("<i", data, 12)[0]
        checksum, lod_count, _matrepl, bodypart_count, bodypart_offset = (
            struct.unpack_from("<iiiii", data, 16)
        )
        self.version = version
        self.checksum = checksum
        self.lod_count = lod_count
        self.bodypart_count = bodypart_count
        self.bodypart_offset = bodypart_offset
        self._data = data
        self._has_topology = has_topology
        self._mdl = mdl
        self._vvd = vvd
        # triangles keyed by (bodypart_index, model_index): list[VtxTriangle]
        self.triangles = self._read()

    def _read(self):
        result = {}
        data = self._data
        mdl = self._mdl
        vertex_base = 0
        for bp_i in range(min(self.bodypart_count, len(mdl.bodyparts))):
            bp_base = self.bodypart_offset + bp_i * 8
            if bp_base + 8 > len(data):
                break
            model_count, model_offset = struct.unpack_from("<ii", data, bp_base)
            models_base = bp_base + model_offset
            mdl_bp = mdl.bodyparts[bp_i]
            for m_i in range(model_count):
                mbase = models_base + m_i * 8
                if mbase + 8 > len(data):
                    break
                lstripmodelcount, _ = 8, 0
                lod_count, lod_offset = struct.unpack_from("<ii", data, mbase)
                model = mdl_bp.models[m_i] if m_i < len(mdl_bp.models) else None
                model_vertex_total = model.vertex_count if model is not None else 0
                if lod_count <= 0 or lod_offset <= 0:
                    vertex_base += model_vertex_total
                    continue
                lod_base = mbase + lod_offset
                mesh_count, mesh_offset, _switch = struct.unpack_from("<iif", data, lod_base)
                mesh_base = lod_base + mesh_offset
                tris: List[VtxTriangle] = []
                for k in range(mesh_count):
                    obase = mesh_base + k * 9
                    if obase + 9 > len(data):
                        break
                    strip_group_count, strip_group_offset = struct.unpack_from("<ii", data, obase)
                    sg_base = obase + strip_group_offset
                    mdl_mesh = (
                        model.meshes[k] if model is not None and k < len(model.meshes) else None
                    )
                    mesh_vertex_offset = mdl_mesh.vertex_offset if mdl_mesh is not None else 0
                    material = mdl_mesh.material if mdl_mesh is not None else 0
                    for sg_i in range(strip_group_count):
                        sbase = sg_base + sg_i * (33 if self._has_topology else 25)
                        if sbase + (33 if self._has_topology else 25) > len(data):
                            break
                        (
                            vertex_count,
                            vertex_offset,
                            index_count,
                            index_offset,
                            strip_count,
                            strip_offset,
                        ) = struct.unpack_from("<iiiiii", data, sbase)
                        vertices = []
                        vbase = sbase + vertex_offset
                        for vi in range(vertex_count):
                            vb = vbase + vi * 9
                            if vb + 9 > len(data):
                                break
                            # 3 weight bytes, bone count, ushort original index, 3 bone bytes
                            orig = struct.unpack_from("<H", data, vb + 4)[0]
                            vertices.append(orig)
                        indices = []
                        ibase = sbase + index_offset
                        for ii in range(index_count):
                            ib = ibase + ii * 2
                            if ib + 2 > len(data):
                                break
                            indices.append(struct.unpack_from("<H", data, ib)[0])
                        strips_base = sbase + strip_offset
                        for si in range(strip_count):
                            sb = strips_base + si * 35
                            if sb + 35 > len(data):
                                break
                            (
                                s_index_count,
                                s_index_offset,
                                _s_vertex_count,
                                _s_vertex_offset,
                                _bone_count,
                                flags,
                                _bs_count,
                                _bs_offset,
                            ) = struct.unpack_from("<iiiihbii", data, sb)
                            trilist = bool(flags & 0x01)
                            tristrip = bool(flags & 0x02)

                            def resolve(idx_pos: int) -> Optional[int]:
                                if idx_pos < 0 or idx_pos >= len(indices):
                                    return None
                                sv = indices[idx_pos]
                                if sv < 0 or sv >= len(vertices):
                                    return None
                                vindex = vertices[sv] + vertex_base + mesh_vertex_offset
                                if vindex < 0 or vindex >= len(self._vvd.vertices):
                                    return None
                                return vindex

                            if trilist:
                                for t in range(0, s_index_count - 2, 3):
                                    a = resolve(s_index_offset + t)
                                    b = resolve(s_index_offset + t + 2)
                                    c = resolve(s_index_offset + t + 1)
                                    if a is not None and b is not None and c is not None:
                                        tris.append(VtxTriangle(material, (a, b, c)))
                            elif tristrip:
                                for t in range(0, s_index_count - 2):
                                    i0 = s_index_offset + t
                                    i1 = i0 + 1
                                    i2 = i0 + 2
                                    if t % 2 == 0:
                                        a, b, c = resolve(i0), resolve(i2), resolve(i1)
                                    else:
                                        a, b, c = resolve(i0), resolve(i1), resolve(i2)
                                    if a is not None and b is not None and c is not None:
                                        tris.append(VtxTriangle(material, (a, b, c)))
                result[(bp_i, m_i)] = tris
                vertex_base += model_vertex_total
        return result


def read_vtx_for_mdl(mdl: Mdl, vvd: Vvd, path: str) -> Vtx:
    """Load the best available VTX for a model (dx90 preferred, then dx80/sw)."""
    with open(path, "rb") as f:
        data = f.read()
    # Version 47+ has topology fields in strip groups; GMod's models are v49/48.
    return Vtx(mdl, vvd, data, has_topology=mdl.header.version >= 49)


def euler_degrees(rot_radians: Tuple[float, float, float]) -> Tuple[float, float, float]:
    return tuple(math.degrees(x) for x in rot_radians)  # type: ignore[return-value]


def attachment_origin_angles(matrix: Tuple[float, ...]) -> Tuple[Tuple[float, float, float], Tuple[float, float, float]]:
    """Extract translation and degrees from a Source 3x4 row-major matrix."""
    if len(matrix) < 12:
        return (0.0, 0.0, 0.0), (0.0, 0.0, 0.0)
    m00, m10, m20 = matrix[0], matrix[4], matrix[8]
    m21, m22 = matrix[9], matrix[10]
    m11, m12 = matrix[5], matrix[6]
    sy = math.sqrt(m00 * m00 + m10 * m10)
    if sy > 1e-6:
        pitch = math.atan2(m21, m22)
        yaw = math.atan2(-m20, sy)
        roll = math.atan2(m10, m00)
    else:
        pitch = math.atan2(-m12, m11)
        yaw = math.atan2(-m20, sy)
        roll = 0.0
    origin = (matrix[3], matrix[7], matrix[11])
    return origin, tuple(math.degrees(a) for a in (pitch, yaw, roll))  # type: ignore[return-value]


def find_companion(mdl_path: str, suffix: str) -> Optional[str]:
    """Find a companion file case-insensitively (GMod shipped mixed-case names)."""
    base = mdl_path[:-4]
    stem = os.path.splitext(os.path.basename(base))[0]
    directory = os.path.dirname(base)
    if suffix == ".vtx":
        variants = [stem + v for v in (".dx90.vtx", ".dx80.vtx", ".sw.vtx", ".vtx")]
    else:
        variants = [stem + suffix]
    try:
        names = os.listdir(directory)
    except OSError:
        return None
    lowered = {n.lower(): n for n in names}
    for variant in variants:
        actual = lowered.get(variant.lower())
        if actual:
            return os.path.join(directory, actual)
    return None
