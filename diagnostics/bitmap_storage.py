"""Resolve bitmap evidence without copying it into sweep or session folders."""
from pathlib import Path


def bitmap_root(folder):
    marker = folder / "raw-bmp-directory.txt"
    try:
        value = marker.read_text(encoding="utf-8-sig").strip()
    except FileNotFoundError:
        return folder
    path = Path(value)
    if not path.is_absolute() or value.startswith(("\\\\", "//")) or ".." in path.parts:
        raise ValueError("Expected an absolute local bitmap directory")
    return path
