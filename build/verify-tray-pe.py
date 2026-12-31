#!/usr/bin/env python3
"""Verify that a Windows tacit-tray.exe PE binary embeds the PerMonitorV2 application manifest
(RT_MANIFEST = 24
CREATEPROCESS_MANIFEST_RESOURCE_ID = 1) and does not statically import SetProcessDpiAwarenessContext.

Uses only the Python standard library so it runs in both CI and build/smoke.sh without extra tools.
"""

from __future__ import annotations

import struct
import sys
from pathlib import Path

RT_MANIFEST = 24
CREATEPROCESS_MANIFEST_RESOURCE_ID = 1
REQUIRED_MANIFEST_MARKERS = (
    "PerMonitorV2",
    "http://schemas.microsoft.com/SMI/2016/WindowsSettings",
    "true/pm",
    "http://schemas.microsoft.com/SMI/2005/WindowsSettings",
    "{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}",
    'level="asInvoker"',
)
FORBIDDEN_STATIC_IMPORTS = ("SetProcessDpiAwarenessContext",)


def rva_to_offset(rva: int, sections: list[tuple[int, int, int, int]]) -> int | None:
    for vaddr, vsize, raw_ptr, raw_size in sections:
        span = max(vsize, raw_size)
        if vaddr <= rva < vaddr + span:
            off = raw_ptr + (rva - vaddr)
            if off < raw_ptr + raw_size:
                return off
    return None


def read_c_string(data: bytes, offset: int) -> str:
    end = data.find(b"\x00", offset)
    if end < 0:
        end = len(data)
    return data[offset:end].decode("ascii", errors="replace")


def parse_pe(data: bytes) -> tuple[list[tuple[int | None, bytes]], set[str]]:
    if len(data) < 0x40 or data[:2] != b"MZ":
        raise ValueError("not a PE executable (missing MZ header)")

    pe_off = struct.unpack_from("<I", data, 0x3C)[0]
    if pe_off + 24 > len(data) or data[pe_off : pe_off + 4] != b"PE\x00\x00":
        raise ValueError("not a PE executable (missing PE signature)")

    num_sections = struct.unpack_from("<H", data, pe_off + 6)[0]
    opt_size = struct.unpack_from("<H", data, pe_off + 20)[0]
    opt_off = pe_off + 24
    if opt_off + opt_size > len(data):
        raise ValueError("truncated optional header")

    magic = struct.unpack_from("<H", data, opt_off)[0]
    if magic == 0x10B:  # PE32
        is_pe64 = False
        num_rvas_off = opt_off + 92
        dd_off = opt_off + 96
    elif magic == 0x20B:  # PE32+
        is_pe64 = True
        num_rvas_off = opt_off + 108
        dd_off = opt_off + 112
    else:
        raise ValueError(f"unsupported PE optional header magic: 0x{magic:x}")

    num_rvas = struct.unpack_from("<I", data, num_rvas_off)[0]
    dirs: list[tuple[int, int]] = []
    for i in range(min(num_rvas, 16)):
        rva, size = struct.unpack_from("<II", data, dd_off + i * 8)
        dirs.append((rva, size))

    sec_off = opt_off + opt_size
    sections: list[tuple[int, int, int, int]] = []
    for i in range(num_sections):
        entry = sec_off + i * 40
        vsize, vaddr, raw_size, raw_ptr = struct.unpack_from("<IIII", data, entry + 8)
        sections.append((vaddr, vsize, raw_ptr, raw_size))

    imports = parse_imports(data, dirs[1] if len(dirs) > 1 else (0, 0), sections, is_pe64)
    manifests = parse_manifests(data, dirs[2] if len(dirs) > 2 else (0, 0), sections)
    return manifests, imports


def parse_imports(
    data: bytes,
    import_dir: tuple[int, int],
    sections: list[tuple[int, int, int, int]],
    is_pe64: bool,
) -> set[str]:
    rva, size = import_dir
    if rva == 0 or size == 0:
        return set()
    desc_off = rva_to_offset(rva, sections)
    if desc_off is None:
        return set()

    imported: set[str] = set()
    thunk_fmt = "<Q" if is_pe64 else "<I"
    thunk_step = 8 if is_pe64 else 4
    ordinal_flag = 1 << 63 if is_pe64 else 1 << 31

    while desc_off + 20 <= len(data):
        orig_first, _ts, _fwd, name_rva, first_thunk = struct.unpack_from("<IIIII", data, desc_off)
        if orig_first == 0 and name_rva == 0 and first_thunk == 0:
            break
        desc_off += 20

        thunk_rva = orig_first or first_thunk
        thunk_off = rva_to_offset(thunk_rva, sections) if thunk_rva else None
        if thunk_off is None:
            continue

        while thunk_off + thunk_step <= len(data):
            val = struct.unpack_from(thunk_fmt, data, thunk_off)[0]
            if val == 0:
                break
            thunk_off += thunk_step
            if val & ordinal_flag:
                continue
            by_name_off = rva_to_offset(val & 0x7FFFFFFF, sections)
            if by_name_off is not None and by_name_off + 2 < len(data):
                imported.add(read_c_string(data, by_name_off + 2))

    return imported


def parse_manifests(
    data: bytes,
    rsrc_dir: tuple[int, int],
    sections: list[tuple[int, int, int, int]],
) -> list[tuple[int | None, bytes]]:
    rva, size = rsrc_dir
    if rva == 0 or size == 0:
        return []
    rsrc_base = rva_to_offset(rva, sections)
    if rsrc_base is None:
        return []

    manifests: list[tuple[int | None, bytes]] = []

    def walk(dir_rel: int, depth: int, res_id: int | None) -> None:
        dir_off = rsrc_base + dir_rel
        if dir_off + 16 > len(data):
            return
        num_named, num_id = struct.unpack_from("<HH", data, dir_off + 12)
        entry_off = dir_off + 16
        for _ in range(num_named + num_id):
            if entry_off + 8 > len(data):
                break
            name_or_id, offset_to_data = struct.unpack_from("<II", data, entry_off)
            entry_off += 8

            if depth == 0 and ((name_or_id & 0x80000000) != 0 or name_or_id != RT_MANIFEST):
                continue

            next_res_id = res_id
            if depth == 1:
                next_res_id = None if (name_or_id & 0x80000000) != 0 else name_or_id

            if offset_to_data & 0x80000000:
                walk(offset_to_data & 0x7FFFFFFF, depth + 1, next_res_id)
            else:
                leaf_off = rsrc_base + offset_to_data
                if leaf_off + 16 <= len(data):
                    data_rva, data_size = struct.unpack_from("<II", data, leaf_off)
                    payload_off = rva_to_offset(data_rva, sections)
                    if payload_off is not None and payload_off + data_size <= len(data):
                        manifests.append((next_res_id, data[payload_off : payload_off + data_size]))

    walk(0, 0, None)
    return manifests


def verify_pe_bytes(data: bytes) -> None:
    manifests, imports = parse_pe(data)
    if len(manifests) != 1:
        raise AssertionError(
            f"PE Resource Directory must contain exactly 1 RT_MANIFEST (24) entry, found {len(manifests)}"
        )

    res_id, payload = manifests[0]
    if res_id != CREATEPROCESS_MANIFEST_RESOURCE_ID:
        raise AssertionError(
            f"RT_MANIFEST resource ID must be {CREATEPROCESS_MANIFEST_RESOURCE_ID}, found {res_id!r}"
        )

    manifest_text = payload.decode("utf-8", errors="replace")
    missing = [marker for marker in REQUIRED_MANIFEST_MARKERS if marker not in manifest_text]
    if missing:
        raise AssertionError(f"embedded manifest is missing required markers: {', '.join(missing)}")

    forbidden = [name for name in FORBIDDEN_STATIC_IMPORTS if name in imports]
    if forbidden:
        raise AssertionError(f"PE Import Directory statically imports forbidden Win10+ APIs: {', '.join(forbidden)}")


def main(argv: list[str]) -> int:
    if len(argv) != 2:
        print(f"usage: {argv[0]} <path-to-tacit-tray.exe>", file=sys.stderr)
        return 2
    pe_path = Path(argv[1])
    try:
        verify_pe_bytes(pe_path.read_bytes())
    except Exception as exc:
        print(f"PE verification failed for {pe_path}: {exc}", file=sys.stderr)
        return 1
    print(f"PE verification ok: {pe_path} (RT_MANIFEST=PerMonitorV2, no static SetProcessDpiAwarenessContext import)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
