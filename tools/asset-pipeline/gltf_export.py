"""glTF 2.0 mesh/skin writer for the ACE asset pipeline.

Writes a single skinned mesh for one Source model/body part.  The glTF is an
intermediate: Assimp converts it to binary FBX for S&box ModelDoc.  Unlike the
flat OBJ route, this carries:

* the Source bone hierarchy (nodes + skin + inverse bind matrices),
* per-vertex skin joints/weights from the VVD,
* named materials (so the VMDL remap keys still match the Source texture names),
* UVs/normals/positions in Source model space,
* optional sequence animations decoded from the Source MDL (translation /
  rotation channels per bone, one glTF animation per sequence), with optional
  global pre-rotation and varying-channel filtering (task-27).

Assimp converts the glTF to FBX; VMDL's AnimationList/AnimFile entries then
expose the FBX takes as named sequences (see docs/reports/asset-fidelity.md).
"""
from __future__ import annotations

import base64
import json
import math
import struct
from pathlib import Path
from typing import Dict, List, Optional, Tuple

import numpy as np

from s1model import Mdl, Vvd


# ---------------------------------------------------------------------------
# small matrix helpers (numpy, row-major internally; converted on write)
# ---------------------------------------------------------------------------
def quat_normalize(q):
    x, y, z, w = (float(v) for v in q)
    n = math.sqrt(x * x + y * y + z * z + w * w)
    if n < 1e-8:
        return (0.0, 0.0, 0.0, 1.0)
    return (x / n, y / n, z / n, w / n)


def quat_mul(a, b):
    ax, ay, az, aw = (float(v) for v in a)
    bx, by, bz, bw = (float(v) for v in b)
    return (
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    )


def quat_to_matrix(q) -> np.ndarray:
    x, y, z, w = quat_normalize(q)
    m = np.eye(4, dtype=np.float64)
    m[0, 0] = 1 - 2 * (y * y + z * z)
    m[0, 1] = 2 * (x * y - z * w)
    m[0, 2] = 2 * (x * z + y * w)
    m[1, 0] = 2 * (x * y + z * w)
    m[1, 1] = 1 - 2 * (x * x + z * z)
    m[1, 2] = 2 * (y * z - x * w)
    m[2, 0] = 2 * (x * z - y * w)
    m[2, 1] = 2 * (y * z + x * w)
    m[2, 2] = 1 - 2 * (x * x + y * y)
    return m


def euler_to_matrix(rot_rad) -> np.ndarray:
    """Fallback only; Source's bone quaternion field is preferred."""
    rx, ry, rz = rot_rad
    cx, sx = math.cos(rx), math.sin(rx)
    cy, sy = math.cos(ry), math.sin(ry)
    cz, sz = math.cos(rz), math.sin(rz)
    rx_m = np.array([[1, 0, 0], [0, cx, -sx], [0, sx, cx]], dtype=np.float64)
    ry_m = np.array([[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]], dtype=np.float64)
    rz_m = np.array([[cz, -sz, 0], [sz, cz, 0], [0, 0, 1]], dtype=np.float64)
    m = np.eye(4, dtype=np.float64)
    m[:3, :3] = rz_m @ ry_m @ rx_m
    return m


def local_bone_matrix(bone) -> np.ndarray:
    q = getattr(bone, "quaternion", None)
    valid = q is not None and sum(float(v) * float(v) for v in q) > 1e-10
    m = quat_to_matrix(q) if valid else euler_to_matrix(bone.rotation)
    m[0, 3], m[1, 3], m[2, 3] = bone.position
    return m


def matrix_to_quat(m) -> Tuple[float, float, float, float]:
    """Rotation matrix (3x3, column-vector convention) to a (x, y, z, w) quaternion."""
    m00, m01, m02 = float(m[0][0]), float(m[0][1]), float(m[0][2])
    m10, m11, m12 = float(m[1][0]), float(m[1][1]), float(m[1][2])
    m20, m21, m22 = float(m[2][0]), float(m[2][1]), float(m[2][2])
    trace = m00 + m11 + m22
    if trace > 0.0:
        s = math.sqrt(trace + 1.0) * 2.0
        q = ((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25 * s)
    elif m00 > m11 and m00 > m22:
        s = math.sqrt(1.0 + m00 - m11 - m22) * 2.0
        q = (0.25 * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s)
    elif m11 > m22:
        s = math.sqrt(1.0 + m11 - m00 - m22) * 2.0
        q = ((m01 + m10) / s, 0.25 * s, (m12 + m21) / s, (m02 - m20) / s)
    else:
        s = math.sqrt(1.0 + m22 - m00 - m11) * 2.0
        q = ((m02 + m20) / s, (m12 + m21) / s, 0.25 * s, (m10 - m01) / s)
    return quat_normalize(q)


def clip_frame_local_matrices(mdl: Mdl, clip, frame: int) -> List[np.ndarray]:
    """Local bone matrices of one animation frame (Source model space)."""
    from s1anim import euler_to_quat, normalize_quat

    out: List[np.ndarray] = []
    for i, bone in enumerate(mdl.bones):
        frames = getattr(clip, "frames", 0) or 0
        f = frame if frame < frames else max(frames - 1, 0)
        pos = clip.positions[f][i] if i < len(clip.positions[f]) else bone.position
        if getattr(clip, "rotation_quats", None) is not None:
            q = normalize_quat(clip.rotation_quats[f][i])
        else:
            q = euler_to_quat(clip.rotations[f][i])
        m = quat_to_matrix(q)
        m[0, 3], m[1, 3], m[2, 3] = pos
        out.append(m)
    return out


def clip_frame_globals(mdl: Mdl, clip, frame: int) -> List[np.ndarray]:
    """Global bone matrices of one animation frame (Source model space)."""
    locals_ = clip_frame_local_matrices(mdl, clip, frame)
    globals_: List[np.ndarray] = [np.eye(4, dtype=np.float64)] * len(mdl.bones)
    for i, bone in enumerate(mdl.bones):
        parent = bone.parent
        globals_[i] = globals_[parent] @ locals_[i] if 0 <= parent < i else locals_[i]
    return globals_


def attachment_model_matrix(mdl: Mdl, attachment) -> np.ndarray:
    """Compose a Source attachment's bone-local 3x4 matrix into model space."""
    globals_, _ = global_bone_matrices(mdl)
    local = np.eye(4, dtype=np.float64)
    local[:3, :] = np.asarray(attachment.matrix, dtype=np.float64).reshape(3, 4)
    parent = attachment.bone
    if 0 <= parent < len(globals_):
        return globals_[parent] @ local
    return local


def global_bone_matrices(mdl: Mdl) -> Tuple[List[np.ndarray], List[np.ndarray]]:
    locals_ = [local_bone_matrix(b) for b in mdl.bones]
    globals_: List[np.ndarray] = [np.eye(4, dtype=np.float64)] * len(mdl.bones)
    for i, b in enumerate(mdl.bones):
        parent = b.parent
        globals_[i] = globals_[parent] @ locals_[i] if 0 <= parent < i else locals_[i]
    return globals_, locals_


# ---------------------------------------------------------------------------
# glTF builder
# ---------------------------------------------------------------------------
class _Builder:
    def __init__(self):
        self.buf = bytearray()
        self.views: List[dict] = []
        self.accessors: List[dict] = []

    def _align(self, n: int = 4) -> None:
        while len(self.buf) % n:
            self.buf.append(0)

    def add_view(self, data: bytes, target=None) -> int:
        self._align(1 if target is None else 4)
        # buffers for vertex attributes require 4-byte alignment
        self._align(4)
        off = len(self.buf)
        self.buf += data
        view = {"buffer": 0, "byteOffset": off, "byteLength": len(data)}
        if target is not None:
            view["target"] = target
        self.views.append(view)
        return len(self.views) - 1

    def add_accessor(
        self,
        array: np.ndarray,
        component_type: int,
        type_name: str,
        target=None,
        normalized: bool = False,
        minmax: bool = False,
        count: int = None,
    ) -> int:
        arr = np.ascontiguousarray(array)
        view = self.add_view(arr.tobytes(), target)
        acc = {
            "bufferView": view,
            "componentType": component_type,
            "count": int(count if count is not None else arr.shape[0]),
            "type": type_name,
        }
        if normalized:
            acc["normalized"] = True
        if minmax:
            # min/max are per component, as JSON numbers
            flat = arr.reshape(-1, arr.shape[-1]) if arr.ndim > 1 else arr.reshape(-1, 1)
            acc["min"] = [float(x) for x in flat.min(axis=0)]
            acc["max"] = [float(x) for x in flat.max(axis=0)]
        self.accessors.append(acc)
        return len(self.accessors) - 1


def _material_slot(remap_by_mi: Dict[int, str], material_index: int) -> str:
    return remap_by_mi.get(material_index, f"material_{material_index}")


def write_gltf(
    path: Path,
    mdl: Mdl,
    vvd: Vvd,
    tris,
    bone_names: List[str],
    remap_by_mi: Dict[int, str],
    node_name: str,
    is_static: bool = False,
    clips=None,
    pre_rotation=None,
    channel_mode: str = "all",
    mesh_groups: Optional[List[dict]] = None,
    rest_pose_clip=None,
    rest_pose_frame: int = 0,
) -> dict:
    """Write a skinned glTF file, optionally with sequence animation clips.

    `clips` is a list of s1anim.AnimationClip objects.  Each clip becomes a
    glTF animation targeting the bone nodes (translation + rotation channels),
    which Assimp can convert into FBX takes for S&box.

    `pre_rotation`, if given, is a quaternion (x,y,z,w) applied as a global
    world-space pre-rotation of the whole model (mesh, root bone bind pose,
    inverse bind matrices and root animation channels) before Assimp/FBX.  It
    lets the exporter bake the engine's FBX axis correction into the FBX data
    instead of relying on the VMDL `import_rotation` field, which desynchronised
    the animation take's root orientation from the corrected rest pose in the
    task-27 live probe.

    `channel_mode` selects which animation channels are emitted: "all" writes
    translation+rotation for every bone; "varying" writes only channels whose
    values change across the clip (with one constant fallback channel if a clip
    has no motion), which is the task-27 live-verified skinned-route mode.

    `mesh_groups`, if given, is a list of ``{"name", "tris", "remap_by_mi"}``
    dicts.  One FBX then carries one skinned mesh node per group (used by the
    bodygroup route: one FBX holds every bodypart/model variant as a separate
    node, and VMDL RenderMeshFiles select nodes with ``import_filter``).
    All nodes share the same vertex attributes, skin and skeleton.

    `rest_pose_clip`, if given, is an AnimationClip whose frame
    `rest_pose_frame` (default 0) becomes the model's rest pose: the mesh is
    baked with that pose and every animation is rebased so its rendered result
    is unchanged.  Source models whose bind pose is not the displayed pose
    (e.g. the howitzers, whose loading tray and recoil system are posed by
    their bones) would otherwise render in raw VVD space when no sequence
    plays.  The howitzers need the *last* frame of `load` (assembled, breech
    closed): their idle frame 0 has the breech parts collapsed at the origin
    and only slides them into place on frame 1.
    """
    if channel_mode not in ("all", "varying"):
        raise ValueError(f"unknown channel_mode {channel_mode!r}")
    if is_static:
        raise ValueError("skinned glTF export is not implemented for static-prop models")
    if not mdl.bones:
        raise ValueError("model has no bones")

    b = _Builder()
    nverts = len(vvd.vertices)
    positions = np.zeros((nverts, 3), dtype=np.float32)
    normals = np.zeros((nverts, 3), dtype=np.float32)
    texcoords = np.zeros((nverts, 2), dtype=np.float32)
    joints = np.zeros((nverts, 4), dtype=np.uint16)
    weights = np.zeros((nverts, 4), dtype=np.float32)

    nbones = len(mdl.bones)
    pre_q = None
    pre_m4 = None
    pre_m3 = None
    if pre_rotation is not None:
        pre_q = quat_normalize(pre_rotation)
        pre_m4 = quat_to_matrix(pre_q)
        pre_m3 = pre_m4[:3, :3]
    # Optional rest-pose rebase: C[k] = idle_global * bind_global^-1 maps the
    # bind-space mesh into the idle pose.  The skeleton rest is left untouched
    # (attachments keep their bone-local placement); animations are rebased so
    # they still reproduce Source's rendered pose exactly.
    bind_globals, _ = global_bone_matrices(mdl)
    rebase_c: List[np.ndarray] = []
    rebase_anim: List[np.ndarray] = []  # per bone: parent-side correction A[k]
    rebase_local: List[np.ndarray] = []  # per bone: B[k] = idle_k^-1 * bind_k
    if rest_pose_clip is not None:
        idle_globals = clip_frame_globals(mdl, rest_pose_clip, rest_pose_frame)
        for k in range(nbones):
            inv_bind = np.linalg.inv(bind_globals[k])
            rebase_c.append(idle_globals[k] @ inv_bind)
            rebase_local.append(np.linalg.inv(idle_globals[k]) @ bind_globals[k])
            parent = mdl.bones[k].parent
            if 0 <= parent < nbones:
                # A[k] = bind_parent^-1 * idle_parent (NOT bind_parent *
                # idle_parent^-1): the rebased local must satisfy
                # J'_k(t) = J'_parent(t) * A[k] * L_k(t) * B[k]
                #         = G_k(t) * idle_k^-1 * bind_k
                # given J'_parent(t) = G_parent(t) * idle_parent^-1 *
                # bind_parent, so that the skinned result equals Source's
                # G_k(t) * bind_k^-1.  An earlier inverted product made every
                # non-root bone jump during playback while the rest pose (which
                # does not use A[k]) still matched Source.
                rebase_anim.append(np.linalg.inv(bind_globals[parent]) @ idle_globals[parent])
            else:
                rebase_anim.append(np.eye(4, dtype=np.float64))
    for i, v in enumerate(vvd.vertices):
        pos = np.asarray(v.position, dtype=np.float64)
        nrm = np.asarray(v.normal, dtype=np.float64)
        if rebase_c:
            pos_b = np.zeros(3, dtype=np.float64)
            nrm_b = np.zeros(3, dtype=np.float64)
            total = 0.0
            for k in range(min(v.bone_count, 3)):
                bone = v.bones[k]
                if bone < 0 or bone >= nbones:
                    bone = 0
                w = float(v.weights[k])
                if w <= 0:
                    continue
                c = rebase_c[bone]
                pos_b += w * (c[:3, :3] @ pos + c[:3, 3])
                nrm_b += w * (c[:3, :3] @ nrm)
                total += w
            if total > 1e-8:
                pos = pos_b / total
                nrm = nrm_b / total
        if pre_m3 is not None:
            positions[i] = pre_m3 @ pos
            normals[i] = pre_m3 @ nrm
        else:
            positions[i] = pos
            normals[i] = nrm
        # glTF texture coordinates use the top-left origin, as do Source VVD UVs.
        texcoords[i] = v.uv
        count = v.bone_count
        if count <= 0:
            joints[i, 0] = 0
            weights[i, 0] = 1.0
        else:
            count = min(count, 3)
            total = 0.0
            for k in range(count):
                bone = v.bones[k]
                if bone < 0 or bone >= nbones:
                    bone = 0
                w = float(v.weights[k])
                if w < 0:
                    w = 0.0
                joints[i, k] = bone
                weights[i, k] = w
                total += w
            if total <= 1e-8:
                weights[i, 0] = 1.0
            else:
                weights[i, :count] /= total

    # glTF primitive indices need to be grouped by material.  Keep the triangle
    # order/winding of the Source VTX data (the same order used by the working
    # OBJ->FBX visual route).
    mesh_defs = mesh_groups if mesh_groups is not None else [
        {"name": node_name, "tris": tris, "remap_by_mi": remap_by_mi}
    ]

    # Shared vertex attributes: VVD vertex indices are global to the model, so
    # every mesh node references the same attribute accessors; only indices,
    # primitives and materials differ per mesh node.
    attr_pos = b.add_accessor(positions, 5126, "VEC3", target=34962, minmax=True)
    attr_nrm = b.add_accessor(normals, 5126, "VEC3", target=34962)
    attr_uv = b.add_accessor(texcoords, 5126, "VEC2", target=34962)
    attr_joints = b.add_accessor(joints, 5123, "VEC4", target=34962)
    attr_weights = b.add_accessor(weights, 5126, "VEC4", target=34962)

    materials: List[dict] = []
    material_index_by_name: Dict[str, int] = {}
    gltf_meshes: List[dict] = []
    mesh_stats: List[dict] = []
    total_triangles = 0
    for mesh_def in mesh_defs:
        m_name = str(mesh_def.get("name", node_name))
        m_tris = mesh_def.get("tris") or []
        m_remap = mesh_def.get("remap_by_mi") or {}
        groups: Dict[int, List[int]] = {}
        for tri in m_tris:
            gi = groups.setdefault(tri.material_index, [])
            gi.extend(tri.indices)
        primitives: List[dict] = []
        for mat_index, flat_indices in sorted(groups.items()):
            if not flat_indices:
                continue
            name = _material_slot(m_remap, mat_index)
            if name not in material_index_by_name:
                material_index_by_name[name] = len(materials)
                materials.append(
                    {
                        "name": name,
                        "pbrMetallicRoughness": {
                            "baseColorFactor": [1.0, 1.0, 1.0, 1.0],
                            "metallicFactor": 0.0,
                            "roughnessFactor": 1.0,
                        },
                        "doubleSided": False,
                    }
                )
            indices = np.asarray(flat_indices, dtype=np.uint32).reshape(-1, 1)
            idx_accessor = b.add_accessor(indices, 5125, "SCALAR", target=34963)
            primitives.append(
                {
                    "attributes": {
                        "POSITION": attr_pos,
                        "NORMAL": attr_nrm,
                        "TEXCOORD_0": attr_uv,
                        "JOINTS_0": attr_joints,
                        "WEIGHTS_0": attr_weights,
                    },
                    "indices": idx_accessor,
                    "material": material_index_by_name[name],
                    "mode": 4,
                }
            )
        if not primitives:
            continue
        gltf_meshes.append({"name": m_name, "primitives": primitives})
        tri_count = sum(len(v) for v in groups.values()) // 3
        total_triangles += tri_count
        mesh_stats.append({"name": m_name, "triangles": tri_count, "primitives": len(primitives)})
    if not gltf_meshes:
        raise ValueError("no triangles to export")

    # nodes: one per bone (glTF order equals Source bone order), then the mesh node
    globals_, locals_ = global_bone_matrices(mdl)
    nodes: List[dict] = []
    root_bone_indices = set()
    for i, bone in enumerate(mdl.bones):
        is_root = not (0 <= bone.parent < nbones and bone.parent != i)
        if is_root:
            root_bone_indices.add(i)
        t = np.asarray(bone.position, dtype=np.float64)
        if is_root and pre_m3 is not None:
            t = pre_m3 @ t
        node = {
            "name": bone_names[i] if i < len(bone_names) else f"bone_{i}",
            "translation": [float(t[0]), float(t[1]), float(t[2])],
        }
        q = getattr(bone, "quaternion", None)
        if q is None:
            # should not happen for parsed MDLs; leave identity
            q = (0.0, 0.0, 0.0, 1.0)
        q = quat_normalize(q)
        if is_root and pre_q is not None:
            q = quat_normalize(quat_mul(pre_q, q))
        if abs(q[0]) + abs(q[1]) + abs(q[2]) + abs(q[3] - 1.0) > 1e-7:
            node["rotation"] = [q[0], q[1], q[2], q[3]]
        nodes.append(node)
    roots: List[int] = []
    for i, bone in enumerate(mdl.bones):
        if 0 <= bone.parent < nbones and bone.parent != i:
            nodes[bone.parent].setdefault("children", []).append(i)
        else:
            roots.append(i)
    for mesh_i, mesh in enumerate(gltf_meshes):
        mesh_node_index = len(nodes)
        nodes.append({"name": mesh["name"], "mesh": mesh_i, "skin": 0})
        roots.append(mesh_node_index)

    # inverse bind matrices = inverse(global bone bind transform).
    # glTF stores matrices column-major.
    ibm = np.zeros((nbones, 4, 4), dtype=np.float32)
    for i in range(nbones):
        g = globals_[i] if pre_m4 is None else pre_m4 @ globals_[i]
        inv = np.linalg.inv(g)
        ibm[i] = inv.T.astype(np.float32)
    ibm_accessor = b.add_accessor(ibm.reshape(nbones, 16), 5126, "MAT4")

    # ---- optional sequence animations -------------------------------------
    gltf_animations = []
    animation_stats = []
    if clips:
        from s1anim import normalize_quat

        for clip in clips:
            frames = int(getattr(clip, "frames", 0) or 0)
            if frames <= 0:
                continue
            fps = float(getattr(clip, "fps", 0.0) or 30.0)
            times = [i / fps for i in range(frames)]
            # Add an explicit closing key at frames/fps so the clip duration is
            # frames/fps and looping pilots land on the first pose.
            closing_index = 0 if getattr(clip, "looping", False) else frames - 1
            times.append(frames / fps)
            times_arr = np.asarray(times, dtype=np.float32).reshape(-1, 1)
            input_accessor = b.add_accessor(times_arr, 5126, "SCALAR", minmax=True)

            translation_keys = []
            rotation_keys = []
            include_t = [channel_mode == "all"] * nbones
            include_r = [channel_mode == "all"] * nbones
            for bone_i in range(nbones):
                pos_keys = []
                rot_keys = []
                prev_q = None
                for frame in range(frames):
                    p = clip.positions[frame][bone_i] if bone_i < len(clip.positions[frame]) else mdl.bones[bone_i].position
                    if getattr(clip, "rotation_quats", None) is not None:
                        q = clip.rotation_quats[frame][bone_i]
                    else:
                        from s1anim import euler_to_quat
                        q = euler_to_quat(clip.rotations[frame][bone_i])
                    if rebase_local:
                        # Rebase the take onto the baked rest pose: the joint
                        # matrices J(t) = G(t) * idle^-1 * bind keep the
                        # rendered result identical to Source's G(t) * bind^-1
                        # while the rest pose now equals the idle pose.
                        L = quat_to_matrix(q)
                        L[0, 3], L[1, 3], L[2, 3] = p
                        L = rebase_anim[bone_i] @ L @ rebase_local[bone_i]
                        p = (L[0, 3], L[1, 3], L[2, 3])
                        q = matrix_to_quat(L[:3, :3])
                    pos_keys.append([float(p[0]), float(p[1]), float(p[2])])
                    q = normalize_quat(q)
                    if prev_q is not None and sum(q[k] * prev_q[k] for k in range(4)) < 0.0:
                        q = (-q[0], -q[1], -q[2], -q[3])
                    prev_q = q
                    rot_keys.append([float(q[0]), float(q[1]), float(q[2]), float(q[3])])
                if bone_i in root_bone_indices:
                    if pre_m3 is not None:
                        pos_keys = [
                            [float(v) for v in (pre_m3 @ np.asarray(p, dtype=np.float64))]
                            for p in pos_keys
                        ]
                    if pre_q is not None:
                        # Root animation channels are world-space local transforms;
                        # left-multiply by the pre-rotation so the take's root pose
                        # stays consistent with the pre-rotated bind skeleton.
                        rot_keys = [
                            [float(v) for v in quat_normalize(quat_mul(pre_q, q))]
                            for q in rot_keys
                        ]
                if channel_mode == "varying":
                    t_span = 0.0
                    for c in range(3):
                        vals = [k[c] for k in pos_keys]
                        t_span = max(t_span, max(vals) - min(vals))
                    r0 = rot_keys[0]
                    r_diff = max(abs(k[c] - r0[c]) for k in rot_keys for c in range(4))
                    include_t[bone_i] = t_span > 1e-3
                    include_r[bone_i] = r_diff > 1e-4
                    # A constant channel still matters when its value differs
                    # from the node's rest (bind) transform: dropping it would
                    # leave the bone at bind while Source poses it differently
                    # (e.g. the howitzer static_prop idle rotation or the
                    # tankgun_new barrel frame-0 translation).  Such channels
                    # must be kept or the rendered pose disagrees with Source.
                    if not include_t[bone_i]:
                        rest_t = nodes[bone_i].get("translation", [0.0, 0.0, 0.0])
                        if max(abs(pos_keys[0][c] - rest_t[c]) for c in range(3)) > 1e-3:
                            include_t[bone_i] = True
                    if not include_r[bone_i]:
                        rest_r = nodes[bone_i].get("rotation", [0.0, 0.0, 0.0, 1.0])
                        same = max(abs(r0[c] - rest_r[c]) for c in range(4))
                        flipped = max(abs(r0[c] + rest_r[c]) for c in range(4))
                        if min(same, flipped) > 1e-4:
                            include_r[bone_i] = True
                pos_keys.append(list(pos_keys[closing_index]))
                close_q = list(rot_keys[closing_index])
                if sum(close_q[k] * rot_keys[-1][k] for k in range(4)) < 0.0:
                    close_q = [-v for v in close_q]
                rot_keys.append(close_q)
                translation_keys.append(np.asarray(pos_keys, dtype=np.float32))
                rotation_keys.append(np.asarray(rot_keys, dtype=np.float32))

            if not any(include_t) and not any(include_r):
                # Preserve one channel (and therefore the FBX take index) for a
                # clip with no motion, preferring a non-root child bone so the
                # constant channel does not touch the skeleton root.
                fallback = next((i for i in range(nbones) if i not in root_bone_indices), 0)
                include_t[fallback] = True

            samplers = []
            channels = []
            for bone_i in range(nbones):
                if include_t[bone_i]:
                    t_acc = b.add_accessor(translation_keys[bone_i], 5126, "VEC3")
                    t_sampler = len(samplers)
                    samplers.append({"input": input_accessor, "output": t_acc, "interpolation": "LINEAR"})
                    channels.append(
                        {"sampler": t_sampler, "target": {"node": bone_i, "path": "translation"}}
                    )
                if include_r[bone_i]:
                    r_acc = b.add_accessor(rotation_keys[bone_i], 5126, "VEC4")
                    r_sampler = len(samplers)
                    samplers.append({"input": input_accessor, "output": r_acc, "interpolation": "LINEAR"})
                    channels.append(
                        {"sampler": r_sampler, "target": {"node": bone_i, "path": "rotation"}}
                    )
            gltf_animations.append(
                {"name": str(getattr(clip, "name", f"clip_{len(gltf_animations)}")),
                 "samplers": samplers, "channels": channels}
            )
            animation_stats.append(
                {"name": gltf_animations[-1]["name"], "frames": frames, "fps": fps,
                 "channels": len(channels)}
            )

    doc = {
        "asset": {"version": "2.0", "generator": "sbox-ace tools/asset-pipeline/gltf_export.py"},
        "scene": 0,
        "scenes": [{"nodes": roots}],
        "nodes": nodes,
        "meshes": gltf_meshes,
        "skins": [
            {
                "name": "SourceSkeleton",
                "joints": list(range(nbones)),
                "inverseBindMatrices": ibm_accessor,
                "skeleton": roots[0] if roots else 0,
            }
        ],
        "materials": materials,
        "accessors": b.accessors,
        "bufferViews": b.views,
        "animations": gltf_animations,
        "buffers": [
            {
                "byteLength": len(b.buf),
                "uri": "data:application/octet-stream;base64," + base64.b64encode(bytes(b.buf)).decode("ascii"),
            }
        ],
    }
    path.write_text(json.dumps(doc, separators=(",", ":")), encoding="utf-8")
    return {
        "vertices": nverts,
        "triangles": total_triangles,
        "meshes": len(gltf_meshes),
        "mesh_stats": mesh_stats,
        "bones": nbones,
        "materials": [m["name"] for m in materials],
        "animations": animation_stats,
        "gltf_bytes": path.stat().st_size,
    }
