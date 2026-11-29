"""Reads FromSoftware .msgbnd.dcx files (DCX/DFLT zlib -> BND4 -> FMG) and dumps every text table.

Usage: python read_msgbnd.py <file.msgbnd.dcx> <out.json>
Output: {"<fmg name>": {"<id>": "<text>", ...}, ...}
"""
import json
import struct
import sys
import zlib


def undcx(data: bytes) -> bytes:
    if data[:4] != b"DCX\0":
        return data
    kind = data[0x28:0x2C]
    if kind == b"KRAK":
        return unkraken(data)
    if kind != b"DFLT":
        raise ValueError(f"unsupported DCX compression {kind!r}")
    # The zlib stream follows the "DCA" block; find its header (0x78 0xDA / 0x78 0x9C).
    start = data.find(b"DCA\0")
    start = start + 8 if start >= 0 else 0x4C
    return zlib.decompress(data[start:])


def unkraken(data: bytes) -> bytes:
    """Oodle Kraken DCX (the game's own files). Uses the game's oo2core DLL, given by the OODLE_DLL variable."""
    import ctypes
    import os

    dll_path = os.environ.get("OODLE_DLL")
    if not dll_path:
        raise ValueError("Kraken-compressed file: set OODLE_DLL to the game's oo2core_*_win64.dll")
    oodle = ctypes.WinDLL(dll_path)
    decompress = oodle.OodleLZ_Decompress
    decompress.restype = ctypes.c_int64
    decompress.argtypes = [ctypes.c_char_p, ctypes.c_int64, ctypes.c_char_p, ctypes.c_int64] + [ctypes.c_int64] * 10
    uncompressed_size = struct.unpack_from(">I", data, 0x1C)[0]
    compressed_size = struct.unpack_from(">I", data, 0x20)[0]
    start = data.find(b"DCA\0") + 8
    src = data[start:start + compressed_size]
    dst = ctypes.create_string_buffer(uncompressed_size)
    got = decompress(src, len(src), dst, uncompressed_size, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3)
    if got != uncompressed_size:
        raise ValueError(f"Oodle returned {got} bytes, expected {uncompressed_size}")
    return dst.raw


def bnd4_files(data: bytes):
    """Yields (name, bytes) for each file of a BND4 archive (entries of the size given at 0x20, from 0x40)."""
    if data[:4] != b"BND4":
        raise ValueError("not a BND4 archive")
    file_count = struct.unpack_from("<i", data, 0x0C)[0]
    entry_size = struct.unpack_from("<q", data, 0x20)[0]
    unicode = data[0x30] == 1
    for i in range(file_count):
        pos = 0x40 + i * entry_size
        size = struct.unpack_from("<q", data, pos + 8)[0]
        data_offset, file_id, name_offset = struct.unpack_from("<IiI", data, pos + 24)
        name = read_utf16(data, name_offset) if unicode else data[name_offset:data.index(b"\0", name_offset)].decode("shift_jis")
        yield name, data[data_offset:data_offset + size]

def read_utf16(data: bytes, offset: int) -> str:
    end = offset
    while data[end:end + 2] != b"\0\0":
        end += 2
    return data[offset:end].decode("utf-16-le")


def fmg_strings(data: bytes) -> dict:
    version = data[2]
    group_count = struct.unpack_from("<i", data, 0x0C)[0]
    if version == 2:  # Sekiro / DS3 / Bloodborne: 64-bit offsets
        offsets_at = struct.unpack_from("<q", data, 0x18)[0]
        groups_at, group_size = 0x28, 16
        read_offset = lambda i: struct.unpack_from("<q", data, offsets_at + i * 8)[0]
    else:
        offsets_at = struct.unpack_from("<i", data, 0x18)[0]
        groups_at, group_size = 0x1C, 12
        read_offset = lambda i: struct.unpack_from("<i", data, offsets_at + i * 4)[0]
    result = {}
    for g in range(group_count):
        index, first, last = struct.unpack_from("<iii", data, groups_at + g * group_size)
        for k, text_id in enumerate(range(first, last + 1)):
            off = read_offset(index + k)
            if off > 0:
                result[str(text_id)] = read_utf16(data, off)
    return result


def main():
    raw = open(sys.argv[1], "rb").read()
    bnd = undcx(raw)
    tables = {}
    for name, blob in bnd4_files(bnd):
        short = name.replace("\\", "/").split("/")[-1]
        tables[short] = fmg_strings(blob)
    json.dump(tables, open(sys.argv[2], "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    for short, strings in tables.items():
        print(f"{short}: {len(strings)} strings")


if __name__ == "__main__":
    main()
