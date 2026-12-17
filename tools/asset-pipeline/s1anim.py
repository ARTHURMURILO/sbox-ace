"""Source 1 studio-animation reader for the ACE asset pipeline.

Independent Python implementation of the Source MDL animation structures
(`mstudioanimdesc_t`, `mstudioseqdesc_t`, `mstudioanimsection_t` and the
per-bone RLE channels).  It decodes the primary local animation of each
sequence into per-frame local bone positions and Euler rotations.  External
`.ani` blocks are skipped (they cannot be read from the model file).

The decoding is intentionally conservative: out-of-range values produce the
bind-pose value instead of raising, so a single malformed clip does not break
model conversion.
"""
from __future__ import annotations

import math
import struct
from dataclasses import dataclass
from typing import List, Optional, Tuple

from s1model import Mdl

BONE_SIZE = 216
ANIM_DESC_SIZE = 100
SEQ_DESC_SIZE = 212
ANIM_SECTION_SIZE = 8

ANIM_RAW_POS = 0x01
ANIM_RAW_ROT = 0x02
ANIM_ANIM_POS = 0x04
ANIM_ANIM_ROT = 0x08
ANIM_DELTA = 0x10
ANIM_RAW_ROT2 = 0x20

SEQ_LOOPING = 0x0001

Position = Tuple[float, float, float]


class AnimData:
    def __init__(self, data: bytes):
        self.d = data

    # -- safe primitive readers ------------------------------------------------
    def i32(self, o: int) -> int:
        if o < 0 or o + 4 > len(self.d):
            return 0
        return struct.unpack_from("<i", self.d, o)[0]

    def i16(self, o: int) -> int:
        if o < 0 or o + 2 > len(self.d):
            return 0
        return struct.unpack_from("<h", self.d, o)[0]

    def u16(self, o: int) -> int:
        if o < 0 or o + 2 > len(self.d):
            return 0
        return struct.unpack_from("<H", self.d, o)[0]

    def f32(self, o: int) -> float:
        if o < 0 or o + 4 > len(self.d):
            return 0.0
        return struct.unpack_from("<f", self.d, o)[0]

    def half(self, o: int) -> float:
        if o < 0 or o + 2 > len(self.d):
            return 0.0
        try:
            return struct.unpack_from("<e", self.d, o)[0]
        except struct.error:
            return 0.0

    def text(self, base: int, off: int) -> str:
        if off <= 0:
            return ""
        start = base + off
        if start < 0 or start >= len(self.d):
            return ""
        end = self.d.find(b"\0", start)
        if end < 0:
            end = len(self.d)
        return self.d[start:end].decode("ascii", "replace")

    def valid(self, off: int, size: int) -> bool:
        return 0 <= off and off + size <= len(self.d)


@dataclass
class AnimDesc:
    index: int
    start: int
    name: str
    fps: float
    flags: int
    num_frames: int
    anim_block: int
    anim_index: int
    section_index: int
    section_frames: int


@dataclass
class SeqDesc:
    index: int
    start: int
    name: str
    flags: int
    num_blends: int
    anim_index_index: int
    group_size0: int
    group_size1: int


@dataclass
class BoneBase:
    position: Position
    rotation: Position
    position_scale: Position
    rotation_scale: Position
    quaternion: Tuple[float, float, float, float] = (0.0, 0.0, 0.0, 1.0)


@dataclass
class AnimationClip:
    name: str
    fps: float
    frames: int
    looping: bool
    # per frame: positions[bone], rotations_euler_radians[bone]
    positions: List[List[Position]]
    rotations: List[List[Position]]
    source_anim_index: int
    rotation_quats: List[List[Tuple[float, float, float, float]]] = None

    def as_dict(self) -> dict:
        return {
            "name": self.name,
            "fps": self.fps,
            "frames": self.frames,
            "looping": self.looping,
            "source_anim_index": self.source_anim_index,
        }


def read_bone_bases(data: bytes, mdl: Mdl) -> List[BoneBase]:
    ad = AnimData(data)
    out: List[BoneBase] = []
    bone_offset = struct.unpack_from("<i", data, 160)[0]
    for i, bone in enumerate(mdl.bones):
        st = bone_offset + i * BONE_SIZE
        if not ad.valid(st, BONE_SIZE):
            break
        q = normalize_quat(getattr(bone, "quaternion", (0.0, 0.0, 0.0, 1.0)))
        out.append(
            BoneBase(
                position=(ad.f32(st + 32), ad.f32(st + 36), ad.f32(st + 40)),
                rotation=(ad.f32(st + 60), ad.f32(st + 64), ad.f32(st + 68)),
                position_scale=(ad.f32(st + 72), ad.f32(st + 76), ad.f32(st + 80)),
                rotation_scale=(ad.f32(st + 84), ad.f32(st + 88), ad.f32(st + 92)),
                quaternion=q,
            )
        )
    return out


def read_anim_descs(data: bytes, mdl: Mdl) -> List[AnimDesc]:
    ad = AnimData(data)
    out: List[AnimDesc] = []
    for i in range(mdl.animation_count):
        st = mdl.animation_offset + i * ANIM_DESC_SIZE
        if not ad.valid(st, ANIM_DESC_SIZE):
            break
        name = ad.text(st, ad.i32(st + 4)) or f"anim_{i}"
        out.append(
            AnimDesc(
                index=i,
                start=st,
                name=name,
                fps=ad.f32(st + 8),
                flags=ad.i32(st + 12),
                num_frames=ad.i32(st + 16),
                anim_block=ad.i32(st + 52),
                anim_index=ad.i32(st + 56),
                section_index=ad.i32(st + 80),
                section_frames=ad.i32(st + 84),
            )
        )
    return out


def read_seq_descs(data: bytes, mdl: Mdl) -> List[SeqDesc]:
    ad = AnimData(data)
    out: List[SeqDesc] = []
    for i in range(mdl.sequence_count):
        st = mdl.sequence_offset + i * SEQ_DESC_SIZE
        if not ad.valid(st, SEQ_DESC_SIZE):
            break
        out.append(
            SeqDesc(
                index=i,
                start=st,
                name=ad.text(st, ad.i32(st + 4)) or f"sequence_{i}",
                flags=ad.i32(st + 12),
                num_blends=ad.i32(st + 56),
                anim_index_index=ad.i32(st + 60),
                group_size0=ad.i32(st + 68),
                group_size1=ad.i32(st + 72),
            )
        )
    return out


def primary_anim_index(data: bytes, seq: SeqDesc) -> Optional[int]:
    """The converter uses the first non-negative blend entry of a sequence."""
    ad = AnimData(data)
    if seq.anim_index_index <= 0:
        return None
    w = seq.group_size0 if seq.group_size0 > 0 else 1
    h = seq.group_size1 if seq.group_size1 > 0 else 1
    count = seq.num_blends if seq.num_blends > 0 else w * h
    count = max(1, count)
    table = seq.start + seq.anim_index_index
    if not ad.valid(table, count * 2):
        count = 1
        if not ad.valid(table, 2):
            return None
    for i in range(count):
        idx = ad.i16(table + i * 2)
        if idx >= 0:
            return idx
    return None


def _anim_frame_offset(data: bytes, anim: AnimDesc, frame: int) -> Optional[Tuple[int, int]]:
    ad = AnimData(data)
    local_frame = frame
    block = anim.anim_block
    index = anim.anim_index
    if anim.section_frames != 0:
        if anim.num_frames > anim.section_frames and frame == anim.num_frames - 1:
            local_frame = 0
            section = anim.num_frames // anim.section_frames + 1
        else:
            section = frame // anim.section_frames
            local_frame = frame - section * anim.section_frames
        if anim.section_index <= 0:
            return None
        section_off = anim.start + anim.section_index + section * ANIM_SECTION_SIZE
        if not ad.valid(section_off, ANIM_SECTION_SIZE):
            return None
        block = ad.i32(section_off)
        index = ad.i32(section_off + 4)
    if block == -1 or block != 0:
        return None
    if index <= 0:
        return None
    off = anim.start + index
    if not ad.valid(off, 4):
        return None
    return local_frame, off


def _extract_anim_value(data: bytes, value_offset: int, frame: int, scale: float) -> float:
    ad = AnimData(data)
    if not ad.valid(value_offset, 2):
        return 0.0
    ptr = value_offset
    k = frame
    for _ in range(1024):
        if not ad.valid(ptr, 2):
            return 0.0
        valid = data[ptr]
        total = data[ptr + 1]
        if total == 0:
            return 0.0
        if total <= k:
            k -= total
            ptr += (valid + 1) * 2
            continue
        if valid > k:
            sample = ptr + (k + 1) * 2
        else:
            sample = ptr + valid * 2
        if not ad.valid(sample, 2):
            return 0.0
        return ad.i16(sample) * scale
    return 0.0


def _animated_channel(data: bytes, ptr_off: int, channel: int, frame: int, scale: float) -> float:
    ad = AnimData(data)
    if not ad.valid(ptr_off, 6):
        return 0.0
    rel = ad.i16(ptr_off + channel * 2)
    if rel <= 0:
        return 0.0
    return _extract_anim_value(data, ptr_off + rel, frame, scale)


def _animated_vector(data: bytes, ptr_off: int, frame: int, scale: Position) -> Position:
    return (
        _animated_channel(data, ptr_off, 0, frame, scale[0]),
        _animated_channel(data, ptr_off, 1, frame, scale[1]),
        _animated_channel(data, ptr_off, 2, frame, scale[2]),
    )


def _vector48(data: bytes, off: int) -> Position:
    ad = AnimData(data)
    return (ad.half(off), ad.half(off + 2), ad.half(off + 4))


def _quat48(data: bytes, off: int) -> Tuple[float, float, float, float]:
    ad = AnimData(data)
    xb = ad.u16(off)
    yb = ad.u16(off + 2)
    zw = ad.u16(off + 4)
    x = (xb - 32768) / 32768.0
    y = (yb - 32768) / 32768.0
    z = ((zw & 0x7FFF) - 16384) / 16384.0
    t = 1.0 - x * x - y * y - z * z
    w = math.sqrt(t) if t > 0 else 0.0
    if zw & 0x8000:
        w = -w
    return x, y, z, w


def _quat64(data: bytes, off: int) -> Tuple[float, float, float, float]:
    ad = AnimData(data)
    if not ad.valid(off, 8):
        return 0.0, 0.0, 0.0, 1.0
    packed = struct.unpack_from("<Q", data, off)[0]
    xb = packed & 0x1FFFFF
    yb = (packed >> 21) & 0x1FFFFF
    zb = (packed >> 42) & 0x1FFFFF
    wneg = (packed >> 63) & 1
    x = (xb - 1048576) / 1048576.5
    y = (yb - 1048576) / 1048576.5
    z = (zb - 1048576) / 1048576.5
    t = 1.0 - x * x - y * y - z * z
    w = math.sqrt(t) if t > 0 else 0.0
    if wneg:
        w = -w
    return x, y, z, w


def quat_to_euler_radians(q: Tuple[float, float, float, float]) -> Position:
    """Same convention used by the Source animation data / reference converter."""
    x, y, z, w = q
    n = x * x + y * y + z * z + w * w
    if n <= 1e-8:
        return 0.0, 0.0, 0.0
    n = math.sqrt(n)
    x, y, z, w = x / n, y / n, z / n, w / n
    sinx = 2 * (w * x + y * z)
    cosx = 1 - 2 * (x * x + y * y)
    ex = math.atan2(sinx, cosx)
    siny = 2 * (w * y - z * x)
    siny = max(-1.0, min(1.0, siny))
    ey = math.asin(siny)
    sinz = 2 * (w * z + x * y)
    cosz = 1 - 2 * (y * y + z * z)
    ez = math.atan2(sinz, cosz)
    return ex, ey, ez


def _qmul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    )


def _qaxis(axis, angle):
    s = math.sin(angle * 0.5)
    return (axis[0] * s, axis[1] * s, axis[2] * s, math.cos(angle * 0.5))


def euler_to_quat(rot: Position) -> Tuple[float, float, float, float]:
    """Source Euler (x around X, y around Y, z around Z) -> quaternion (x,y,z,w).

    q = qz(z) * qy(y) * qx(x), matching the quaternion field / decomposition
    used by the MDL bones (verified for all bones of the sampled gun models).
    """
    x, y, z = rot
    return _qmul(_qmul(_qaxis((0, 0, 1), z), _qaxis((0, 1, 0), y)), _qaxis((1, 0, 0), x))


def normalize_quat(q):
    x, y, z, w = q
    n = math.sqrt(x * x + y * y + z * z + w * w)
    if n < 1e-8:
        return (0.0, 0.0, 0.0, 1.0)
    return (x / n, y / n, z / n, w / n)


def _decode_bone_frame(
    data: bytes,
    base: BoneBase,
    flags: int,
    data_off: int,
    frame: int,
) -> Tuple[Position, Position, Tuple[float, float, float, float]]:
    is_delta = bool(flags & ANIM_DELTA)
    if flags & ANIM_RAW_POS:
        raw_off = data_off
        if flags & ANIM_RAW_ROT:
            raw_off += 6
        if flags & ANIM_RAW_ROT2:
            raw_off += 8
        position = _vector48(data, raw_off)
    elif flags & ANIM_ANIM_POS:
        ptr = data_off + (6 if (flags & ANIM_ANIM_ROT) else 0)
        position = _animated_vector(data, ptr, frame, base.position_scale)
        if not is_delta:
            position = (
                position[0] + base.position[0],
                position[1] + base.position[1],
                position[2] + base.position[2],
            )
    else:
        position = (0.0, 0.0, 0.0) if is_delta else base.position

    if flags & ANIM_RAW_ROT:
        raw = normalize_quat(_quat48(data, data_off))
        rotation = quat_to_euler_radians(raw)
        quat = raw
    elif flags & ANIM_RAW_ROT2:
        raw = normalize_quat(_quat64(data, data_off))
        rotation = quat_to_euler_radians(raw)
        quat = raw
    elif flags & ANIM_ANIM_ROT:
        rotation = _animated_vector(data, data_off, frame, base.rotation_scale)
        if not is_delta:
            rotation = (
                rotation[0] + base.rotation[0],
                rotation[1] + base.rotation[1],
                rotation[2] + base.rotation[2],
            )
        quat = normalize_quat(euler_to_quat(rotation))
    else:
        rotation = (0.0, 0.0, 0.0) if is_delta else base.rotation
        quat = (0.0, 0.0, 0.0, 1.0) if is_delta else normalize_quat(base.quaternion)
    return position, rotation, quat


def decode_clip(
    data: bytes,
    anim: AnimDesc,
    sequence: SeqDesc,
    bases: List[BoneBase],
) -> Optional[AnimationClip]:
    """Decode the primary animation of one sequence into local bone poses."""
    if anim.num_frames <= 0 or anim.anim_block > 0:
        return None
    bone_count = len(bases)
    is_delta_animation = bool(anim.flags & ANIM_DELTA)
    frames_pos: List[List[Position]] = []
    frames_rot: List[List[Position]] = []
    frames_quat: List[List[Tuple[float, float, float, float]]] = []
    for frame in range(anim.num_frames):
        positions = [
            (0.0, 0.0, 0.0) if is_delta_animation else bases[b].position
            for b in range(bone_count)
        ]
        rotations = [
            (0.0, 0.0, 0.0) if is_delta_animation else bases[b].rotation
            for b in range(bone_count)
        ]
        quats = [
            (0.0, 0.0, 0.0, 1.0) if is_delta_animation else normalize_quat(bases[b].quaternion)
            for b in range(bone_count)
        ]
        resolved = _anim_frame_offset(data, anim, frame)
        if resolved is not None:
            local_frame, current = resolved
            guard = 0
            while _AnimData_ok(data, current, 4) and guard < bone_count * 8:
                bone_index = data[current]
                flags = data[current + 1]
                next_offset = struct.unpack_from("<h", data, current + 2)[0]
                data_offset = current + 4
                if 0 <= bone_index < bone_count:
                    pos, rot, quat = _decode_bone_frame(
                        data, bases[bone_index], flags, data_offset, local_frame
                    )
                    positions[bone_index] = pos
                    rotations[bone_index] = rot
                    quats[bone_index] = quat
                if next_offset <= 0:
                    break
                nxt = current + next_offset
                if nxt <= current or not _AnimData_ok(data, nxt, 4):
                    break
                current = nxt
                guard += 1
        frames_pos.append(positions)
        frames_rot.append(rotations)
        frames_quat.append(quats)
    return AnimationClip(
        name=sequence.name,
        fps=anim.fps if anim.fps > 0 else 30.0,
        frames=anim.num_frames,
        looping=bool(sequence.flags & SEQ_LOOPING),
        positions=frames_pos,
        rotations=frames_rot,
        source_anim_index=anim.index,
        rotation_quats=frames_quat,
    )


def _AnimData_ok(data: bytes, off: int, size: int) -> bool:
    return 0 <= off and off + size <= len(data)


def read_clips(data: bytes, mdl: Mdl) -> Tuple[List[AnimationClip], List[str]]:
    """Return primary-sequence clips and warnings for the model."""
    warnings: List[str] = []
    if mdl.animation_count <= 0 or mdl.sequence_count <= 0 or not mdl.bones:
        return [], warnings
    bases = read_bone_bases(data, mdl)
    if len(bases) != len(mdl.bones):
        warnings.append("bone animation bases shorter than MDL bone list")
        return [], warnings
    anims = read_anim_descs(data, mdl)
    seqs = read_seq_descs(data, mdl)
    clips: List[AnimationClip] = []
    used_names = set()
    for seq in seqs:
        idx = primary_anim_index(data, seq)
        if idx is None or idx < 0 or idx >= len(anims):
            warnings.append(f"sequence {seq.name!r}: no valid primary animation")
            continue
        anim = anims[idx]
        if anim.anim_block > 0:
            warnings.append(
                f"sequence {seq.name!r}: external animblock {anim.anim_block} (ANI) not supported"
            )
            continue
        clip = decode_clip(data, anim, seq, bases)
        if clip is None:
            warnings.append(f"sequence {seq.name!r}: animation {idx} has no decodable frames")
            continue
        name = clip.name.strip().strip("@")
        if not any(ch.isalnum() for ch in name):
            # Source's placeholder sequence is literally "-" (as30, mim146,
            # mim146_folded). ModelDoc rejects it with "Node '-' resolve
            # failure"; use the conventional idle name for a single placeholder
            # clip and a sequence_N fallback otherwise.
            name = "idle" if seq.index == 0 else f"sequence_{seq.index}"
        base_name = name
        n = 2
        while name.lower() in used_names:
            name = f"{base_name}_{n}"
            n += 1
        used_names.add(name.lower())
        clip.name = name
        clips.append(clip)
    return clips, warnings
