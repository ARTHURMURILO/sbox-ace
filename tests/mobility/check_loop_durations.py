#!/usr/bin/env python3
"""Verify AceLoopSound.LoopSeconds against the actual WAV headers.

Engine loop durations are looked up by the asset path derived from
AceEngineData.Sound (lower-case .wav suffix); missile motor loops are the four
WAVs under sounds/acf_extra/ACE/missiles/Motor. The script is run by run.sh
before the dotnet tests.
"""
import glob
import re
import struct
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
ASSETS = ROOT / "packages/ace/Assets"
SOUNDS = ASSETS / "sounds"
LOOP_SOUND = ASSETS / "ace/audio/AceLoopSound.csx"
ENGINE_DATA = ASSETS / "ace/data/AceEngineData.csx"


def wav_duration(path: Path) -> float:
    data = path.read_bytes()
    if data[:4] not in (b"RIFF", b"RF64") or data[8:12] != b"WAVE":
        raise ValueError("not a WAV file")
    pos = 12
    fmt = None
    data_size = None
    fact = None
    while pos + 8 <= len(data):
        cid = data[pos:pos + 4]
        size = struct.unpack_from("<I", data, pos + 4)[0]
        payload = data[pos + 8:pos + 8 + size]
        if cid == b"fmt ":
            fmt = struct.unpack_from("<HHIIHH", payload, 0)
        elif cid == b"fact":
            fact = struct.unpack_from("<I", payload, 0)[0]
        elif cid == b"data":
            data_size = size
        pos += 8 + size + (size & 1)
    if fmt is None or data_size is None:
        raise ValueError("missing fmt/data chunk")
    tag, channels, rate, byte_rate, _align, bits = fmt
    if tag == 1 and byte_rate > 0:
        return data_size / byte_rate
    if fact and rate:
        return fact / rate
    if byte_rate > 0:
        return data_size / byte_rate
    return data_size / (rate * channels * bits // 8)


def norm_engine_key(sound: str) -> str:
    # AceAudio folds source paths; the engine data has three .WAV suffixes whose
    # converted asset is lower-case .wav.
    return "sounds/" + str(Path(sound).with_suffix(".wav")).replace("\\", "/")


def main() -> int:
    table_text = LOOP_SOUND.read_text()
    table = {}
    for path, secs in re.findall(r'\{\s*"([^"]+\.wav)",\s*([0-9.]+)f\s*\}', table_text):
        table[path] = float(secs)
    engine_text = ENGINE_DATA.read_text()
    engine_sounds = sorted(set(re.findall(r'Sound\s*=\s*"([^"]+)"', engine_text)))
    expected = {}
    missing_assets = []
    for sound in engine_sounds:
        key = norm_engine_key(sound)
        wav = SOUNDS / key[len("sounds/"):]
        if not wav.is_file():
            missing_assets.append(key)
            continue
        expected[key] = wav_duration(wav)
    for wav in sorted((SOUNDS / "acf_extra/ACE/missiles/Motor").glob("*.wav")):
        expected["sounds/" + wav.relative_to(SOUNDS).as_posix()] = wav_duration(wav)

    failures = []
    if missing_assets:
        failures.append(f"engine WAV assets missing: {missing_assets}")
    missing_keys = sorted(set(expected) - set(table))
    extra_keys = sorted(set(table) - set(expected))
    if missing_keys:
        failures.append(f"keys missing from AceLoopSound.LoopSeconds: {missing_keys}")
    if extra_keys:
        failures.append(f"keys in AceLoopSound.LoopSeconds with no WAV: {extra_keys}")
    for key in sorted(set(table) & set(expected)):
        if abs(table[key] - expected[key]) > 0.002:
            failures.append(f"{key}: table {table[key]:.3f}s vs WAV {expected[key]:.3f}s")
    if failures:
        print("loop duration table: FAIL")
        for f in failures:
            print("  -", f)
        return 1
    print(f"loop duration table: PASS ({len(table)} engine/motor WAV loops match AceLoopSound.LoopSeconds)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
