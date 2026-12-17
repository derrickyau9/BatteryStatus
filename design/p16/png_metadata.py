"""Drop local render paths and timestamps without decoding the pixel data."""
from pathlib import Path
import struct
import zlib


def remove_metadata(path: Path):
    data = path.read_bytes()
    if not data.startswith(b"\x89PNG\r\n\x1a\n"):
        raise ValueError("Expected a PNG file")
    result = bytearray(data[:8])
    start = 8
    while start < len(data):
        length, tag = struct.unpack_from(">I4s", data, start)
        end = start + 12 + length
        if end > len(data) or zlib.crc32(data[start+4:end-4]) != struct.unpack_from(">I", data, end-4)[0]:
            raise ValueError("Invalid PNG chunk")
        if tag not in {b"tEXt", b"zTXt", b"iTXt", b"tIME", b"eXIf"}:
            result.extend(data[start:end])
        start = end
        if tag == b"IEND":
            if start != len(data):
                raise ValueError("Unexpected trailing PNG data")
            if result != data:
                path.write_bytes(result)
            return
    raise ValueError("Missing PNG end marker")
