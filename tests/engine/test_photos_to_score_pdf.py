"""Tests for the phone-photo → clean-PDF preprocessing pipeline.

We synthesize "phone photo" inputs at runtime (perspective-warped white
rectangles with horizontal lines) rather than committing real photos to
the repo — these tests run anywhere cv2 + Pillow are installed.
"""
from __future__ import annotations

import io

import numpy as np
import pytest


def _synth_page(width: int = 900, height: int = 1200, with_staves: bool = True) -> np.ndarray:
    """Create a flat 'photo' of a page: dark margin, white sheet, optional staves."""
    import cv2

    img = np.full((height, width, 3), 30, dtype=np.uint8)
    cv2.rectangle(img, (80, 60), (width - 80, height - 60), (245, 245, 240), -1)
    if with_staves:
        for y in range(200, height - 100, 80):
            cv2.line(img, (130, y), (width - 130, y), (0, 0, 0), 2)
    return img


def _to_jpeg(img: np.ndarray) -> bytes:
    import cv2
    ok, buf = cv2.imencode(".jpg", img, [int(cv2.IMWRITE_JPEG_QUALITY), 90])
    assert ok
    return buf.tobytes()


def _warp_to_trapezoid(img: np.ndarray, skew_px: int = 80) -> np.ndarray:
    """Pretend the page was photographed at an angle by warping a flat
    sheet into a left-narrower trapezoid."""
    import cv2

    h, w = img.shape[:2]
    src = np.float32([[0, 0], [w - 1, 0], [w - 1, h - 1], [0, h - 1]])
    dst = np.float32([[skew_px, 0], [w - 1, skew_px], [w - 1, h - 1 - skew_px], [skew_px, h - 1]])
    matrix = cv2.getPerspectiveTransform(src, dst)
    return cv2.warpPerspective(img, matrix, (w, h), borderValue=(20, 20, 20))


def test_preprocess_photo_flat_page():
    from masterclass.engine.photos_to_score_pdf import preprocess_photo

    img = _synth_page()
    cleaned, meta = preprocess_photo(_to_jpeg(img))
    assert cleaned[:8] == b"\x89PNG\r\n\x1a\n"  # PNG magic
    assert meta["perspective_corrected"] is True
    assert meta["fallback"] is None
    assert meta["height"] > 100 and meta["width"] > 100


def test_preprocess_photo_perspective_corrected_trapezoid():
    """When fed a perspective-warped page, the output should be roughly
    rectangular and the perspective_corrected flag should be set."""
    from masterclass.engine.photos_to_score_pdf import preprocess_photo

    flat = _synth_page()
    warped = _warp_to_trapezoid(flat, skew_px=70)
    cleaned, meta = preprocess_photo(_to_jpeg(warped))
    assert meta["perspective_corrected"] is True, "trapezoid should be detected and warped back"


def test_preprocess_photo_no_corners_falls_back():
    """A photo with no detectable page corners (uniform texture) should
    still produce a usable output via the fallback path."""
    from masterclass.engine.photos_to_score_pdf import (
        FALLBACK_NO_CORNERS,
        preprocess_photo,
    )

    # Pure-grey image: no page edges to detect.
    grey = np.full((800, 600, 3), 128, dtype=np.uint8)
    cleaned, meta = preprocess_photo(_to_jpeg(grey))
    assert meta["fallback"] == FALLBACK_NO_CORNERS
    assert meta["perspective_corrected"] is False
    # We still got *something* — the threshold pass runs on the raw image.
    assert len(cleaned) > 100


def test_preprocess_photo_undecodable_raises():
    from masterclass.engine.photos_to_score_pdf import preprocess_photo

    with pytest.raises(ValueError):
        preprocess_photo(b"not-an-image-at-all")


def test_photos_to_score_pdf_produces_multi_page_pdf():
    from masterclass.engine.photos_to_score_pdf import photos_to_score_pdf

    pages = [_to_jpeg(_synth_page()), _to_jpeg(_synth_page()), _to_jpeg(_synth_page())]
    pdf, meta = photos_to_score_pdf(pages)
    assert pdf[:8] == b"%PDF-1.4" or pdf[:5] == b"%PDF-"  # PDF magic
    assert len(meta) == 3
    assert all(m["perspective_corrected"] for m in meta)

    # Round-trip the PDF and confirm it really has 3 pages.
    import fitz
    with fitz.open(stream=pdf, filetype="pdf") as doc:
        assert doc.page_count == 3


def test_photos_to_score_pdf_empty_raises():
    from masterclass.engine.photos_to_score_pdf import photos_to_score_pdf
    with pytest.raises(ValueError):
        photos_to_score_pdf([])


def test_is_photo_helpers_accept_expected_inputs():
    from masterclass.engine.photos_to_score_pdf import (
        is_photo_content_type,
        is_photo_filename,
    )
    assert is_photo_filename("page1.jpg")
    assert is_photo_filename("Score.PNG")
    assert is_photo_filename("page.webp")
    assert is_photo_filename("scan.tiff")
    assert not is_photo_filename("score.pdf")
    assert not is_photo_filename("")
    assert is_photo_content_type("image/jpeg")
    assert is_photo_content_type("image/png; charset=binary")
    assert not is_photo_content_type("application/pdf")
    assert not is_photo_content_type(None)
