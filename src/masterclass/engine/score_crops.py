"""Score image crop helpers."""
from __future__ import annotations

import io

from PIL import Image


def crop_region(page_png: bytes, bbox: dict, *, pad_frac: float = 0.0) -> bytes:
    """Crop a normalized [0,1] bbox region {x,y,w,h} (fractions of page) from a PNG, return PNG bytes.
    pad_frac expands the crop by that fraction of the page on each side (clamped to [0,1]).
    Raises ValueError on an invalid/empty bbox."""
    if not isinstance(bbox, dict):
        raise ValueError("invalid bbox")
    try:
        x = float(bbox["x"])
        y = float(bbox["y"])
        w = float(bbox["w"])
        h = float(bbox["h"])
    except (KeyError, TypeError, ValueError) as exc:
        raise ValueError("invalid bbox") from exc
    if w <= 0 or h <= 0:
        raise ValueError("invalid/empty bbox")

    with Image.open(io.BytesIO(page_png)) as img:
        left_f = max(0.0, min(1.0, x - pad_frac))
        top_f = max(0.0, min(1.0, y - pad_frac))
        right_f = max(0.0, min(1.0, x + w + pad_frac))
        bottom_f = max(0.0, min(1.0, y + h + pad_frac))

        left = round(left_f * img.width)
        top = round(top_f * img.height)
        right = round(right_f * img.width)
        bottom = round(bottom_f * img.height)
        if right <= left or bottom <= top:
            raise ValueError("invalid/empty bbox")

        out = io.BytesIO()
        img.crop((left, top, right, bottom)).save(out, format="PNG")
        return out.getvalue()


def crop_measure(page_png: bytes, bar: dict, *, pad_frac: float = 0.04) -> bytes:
    """Crop a single measure given a score_map 'bar' dict that has bar['bbox'] = {x,y,w,h}."""
    return crop_region(page_png, bar["bbox"], pad_frac=pad_frac)


def crop_system(page_png: bytes, system: dict, *, pad_frac: float = 0.02) -> bytes:
    """Crop a whole system given a score_map 'system'/'bar' dict with a 'system_bbox' or 'bbox'."""
    bbox = system.get("system_bbox") or system.get("bbox")
    return crop_region(page_png, bbox, pad_frac=pad_frac)
