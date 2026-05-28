"""Convert phone-camera photos of a music score into a clean PDF
that the existing Audiveris OMR + score_prep pipeline can consume.

Why a PDF? The downstream score_prep code already expects a PDF stored
at ``reference/score_pdf``. Bundling the cleaned photos into a single
PDF means zero changes elsewhere in the pipeline — Audiveris, the
rasterizer, the matcher, the player UI all keep working unchanged.

What "cleaning" does for each photo:
  1. Decode the image (JPEG/PNG/TIFF; HEIC is not supported here —
     iOS Safari converts HEIC→JPEG on upload by default).
  2. Find the page edges (the 4 corners of the music sheet) using
     a contour finder over a blurred + Canny-edged greyscale.
  3. Perspective-warp those 4 corners to a rectangle so Audiveris
     sees flat horizontal staves rather than a trapezoid.
  4. Convert to greyscale, run an adaptive threshold so unevenly-lit
     phone photos become high-contrast black-on-white.
  5. Final small rotation (Hough-line based) to pin the staves to
     exactly horizontal — Audiveris is sensitive to skew.

If any step fails (page corners not found, image too small, etc.) we
fall back to the original image cleaned only by the threshold step —
still feedable to Audiveris, just less ideal. The intent is to never
hard-fail at preprocessing; the existing Gemini multimodal fallback in
score_prep is the next safety net.
"""
from __future__ import annotations

import io
import logging
from typing import Iterable

import numpy as np

LOG = logging.getLogger("masterclass.engine.photos_to_score_pdf")

# Output PDF page resolution. 200 DPI matches the page_dpi default that
# score_prep.rasterize_pdf_pages downsamples to; Audiveris does its own
# scale detection, so anything in the 150-300 DPI range is fine.
_OUTPUT_DPI = 200
_LONG_EDGE_PX = 2400  # ~12 inches at 200 DPI; cap output size for speed.

# Supported MIME types and filename suffixes for photo input.
PHOTO_MIME_TYPES = frozenset({
    "image/jpeg", "image/jpg", "image/png", "image/tiff", "image/x-tiff", "image/webp",
})
PHOTO_SUFFIXES = frozenset({".jpg", ".jpeg", ".png", ".tif", ".tiff", ".webp"})

# Tagged when we couldn't find a clean 4-corner page boundary; useful in
# logs/metadata so we can debug accuracy regressions later.
FALLBACK_NO_CORNERS = "no-page-corners-found"
FALLBACK_DECODE_ERROR = "image-decode-failed"


def is_photo_filename(name: str) -> bool:
    name = (name or "").lower()
    return any(name.endswith(ext) for ext in PHOTO_SUFFIXES)


def is_photo_content_type(content_type: str | None) -> bool:
    if not content_type:
        return False
    return content_type.lower().split(";")[0].strip() in PHOTO_MIME_TYPES


def preprocess_photo(image_bytes: bytes) -> tuple[bytes, dict]:
    """Clean a single phone-photo of a music page. Returns (png_bytes, metadata).

    Metadata fields:
      width / height       : output PNG dimensions
      input_width / input_height
      perspective_corrected: True if the 4-corner warp succeeded
      fallback             : str | None — which fallback path we took
      rotation_deg         : final small skew correction applied
    """
    import cv2

    meta: dict = {
        "perspective_corrected": False,
        "fallback": None,
        "rotation_deg": 0.0,
    }
    arr = np.frombuffer(image_bytes, dtype=np.uint8)
    img = cv2.imdecode(arr, cv2.IMREAD_COLOR)
    if img is None:
        # Pillow as a backup decoder — handles a wider set of formats /
        # subsampling modes than OpenCV.
        from PIL import Image
        try:
            with Image.open(io.BytesIO(image_bytes)) as pil:
                pil = pil.convert("RGB")
                img = cv2.cvtColor(np.array(pil), cv2.COLOR_RGB2BGR)
        except Exception as exc:
            LOG.warning("photo decode failed: %s", exc)
            meta["fallback"] = FALLBACK_DECODE_ERROR
            raise ValueError("could not decode image") from exc

    meta["input_height"], meta["input_width"] = img.shape[:2]

    warped = _perspective_correct(img)
    if warped is not None:
        meta["perspective_corrected"] = True
        img = warped
    else:
        meta["fallback"] = FALLBACK_NO_CORNERS
        LOG.info("photo: no clean page corners found; skipping perspective warp")

    img = _resize_to_long_edge(img, _LONG_EDGE_PX)

    rotated, deg = _deskew(img)
    if abs(deg) > 0.05:
        meta["rotation_deg"] = round(deg, 3)
        img = rotated

    thresholded = _to_clean_black_on_white(img)

    meta["height"], meta["width"] = thresholded.shape[:2]
    # Encode as PNG: lossless, predictable file size for downstream PDF bundling.
    ok, buf = cv2.imencode(".png", thresholded)
    if not ok:
        raise RuntimeError("cv2.imencode failed")
    return buf.tobytes(), meta


def photos_to_score_pdf(photos: Iterable[bytes]) -> tuple[bytes, list[dict]]:
    """Preprocess each input photo and bundle the results into a single PDF.

    Page order is preserved from the input iterable. Returns the PDF bytes
    plus a per-page metadata list (same length as input)."""
    from PIL import Image

    pil_pages: list[Image.Image] = []
    per_page_meta: list[dict] = []
    for index, raw in enumerate(photos, start=1):
        png_bytes, meta = preprocess_photo(raw)
        per_page_meta.append(meta)
        with Image.open(io.BytesIO(png_bytes)) as page:
            # PDF pages need a real (not lazy) image. Force a copy.
            pil_pages.append(page.convert("RGB").copy())

    if not pil_pages:
        raise ValueError("no photos provided")

    out = io.BytesIO()
    pil_pages[0].save(
        out,
        format="PDF",
        save_all=True,
        append_images=pil_pages[1:],
        resolution=float(_OUTPUT_DPI),
    )
    return out.getvalue(), per_page_meta


# ---------------------------------------------------------------------------
# Internals
# ---------------------------------------------------------------------------

def _perspective_correct(img: np.ndarray) -> np.ndarray | None:
    """Detect the page rectangle and warp it to a flat rectangle.

    Returns None if no plausible 4-corner page boundary is found, so the
    caller can fall back to the un-warped image rather than a bad warp.
    """
    import cv2

    h, w = img.shape[:2]
    grey = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
    blurred = cv2.GaussianBlur(grey, (5, 5), 0)
    edges = cv2.Canny(blurred, 50, 150)
    edges = cv2.dilate(edges, np.ones((3, 3), np.uint8), iterations=1)

    contours, _ = cv2.findContours(edges, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    if not contours:
        return None

    page_area = h * w
    # Sort by area descending; take the first one that approximates to a
    # quadrilateral and is at least 25% of the photo area (anything smaller
    # is probably a stray rectangle on the page, not the page itself).
    contours = sorted(contours, key=cv2.contourArea, reverse=True)
    for contour in contours[:5]:
        area = cv2.contourArea(contour)
        if area < page_area * 0.25:
            return None  # remaining contours are even smaller
        peri = cv2.arcLength(contour, True)
        approx = cv2.approxPolyDP(contour, 0.02 * peri, True)
        if len(approx) != 4:
            continue
        quad = approx.reshape(4, 2).astype(np.float32)
        ordered = _order_quad_corners(quad)
        warped = _four_point_warp(img, ordered)
        return warped
    return None


def _order_quad_corners(pts: np.ndarray) -> np.ndarray:
    """Reorder 4 (x,y) points into [top-left, top-right, bottom-right, bottom-left]."""
    rect = np.zeros((4, 2), dtype=np.float32)
    s = pts.sum(axis=1)
    rect[0] = pts[np.argmin(s)]  # smallest sum = top-left
    rect[2] = pts[np.argmax(s)]  # largest sum  = bottom-right
    d = np.diff(pts, axis=1)
    rect[1] = pts[np.argmin(d)]  # smallest diff = top-right
    rect[3] = pts[np.argmax(d)]  # largest diff  = bottom-left
    return rect


def _four_point_warp(img: np.ndarray, ordered_corners: np.ndarray) -> np.ndarray:
    import cv2

    (tl, tr, br, bl) = ordered_corners
    width_top = np.linalg.norm(tr - tl)
    width_bottom = np.linalg.norm(br - bl)
    height_left = np.linalg.norm(bl - tl)
    height_right = np.linalg.norm(br - tr)
    out_w = int(max(width_top, width_bottom))
    out_h = int(max(height_left, height_right))
    if out_w < 100 or out_h < 100:
        # Too small to be a real page; bail.
        raise ValueError("warped quad too small")
    dst = np.array([[0, 0], [out_w - 1, 0], [out_w - 1, out_h - 1], [0, out_h - 1]], dtype=np.float32)
    matrix = cv2.getPerspectiveTransform(ordered_corners, dst)
    return cv2.warpPerspective(img, matrix, (out_w, out_h))


def _resize_to_long_edge(img: np.ndarray, target_long_edge: int) -> np.ndarray:
    import cv2

    h, w = img.shape[:2]
    long_edge = max(h, w)
    if long_edge <= target_long_edge:
        return img
    scale = target_long_edge / long_edge
    new_size = (int(round(w * scale)), int(round(h * scale)))
    return cv2.resize(img, new_size, interpolation=cv2.INTER_AREA)


def _deskew(img: np.ndarray) -> tuple[np.ndarray, float]:
    """Estimate residual skew from the dominant horizontal line angles
    (staff lines, after perspective correction) and rotate to compensate."""
    import cv2

    grey = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY) if img.ndim == 3 else img
    edges = cv2.Canny(grey, 50, 150)
    lines = cv2.HoughLinesP(edges, 1, np.pi / 720, threshold=200,
                            minLineLength=grey.shape[1] // 4, maxLineGap=15)
    if lines is None or len(lines) == 0:
        return img, 0.0
    angles: list[float] = []
    for line in lines[:, 0]:
        x1, y1, x2, y2 = line
        if x2 == x1:
            continue
        angle = np.degrees(np.arctan2(y2 - y1, x2 - x1))
        # Keep only near-horizontal lines (staff lines should be ±10°).
        if -10 < angle < 10:
            angles.append(angle)
    if not angles:
        return img, 0.0
    skew_deg = float(np.median(angles))
    if abs(skew_deg) < 0.05:
        return img, 0.0
    h, w = grey.shape[:2]
    matrix = cv2.getRotationMatrix2D((w / 2, h / 2), skew_deg, 1.0)
    rotated = cv2.warpAffine(img, matrix, (w, h),
                             flags=cv2.INTER_CUBIC,
                             borderMode=cv2.BORDER_REPLICATE)
    return rotated, skew_deg


def _to_clean_black_on_white(img: np.ndarray) -> np.ndarray:
    """Adaptive threshold so uneven lighting on a phone photo doesn't
    produce blobs of grey that Audiveris mis-detects as noteheads."""
    import cv2

    grey = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY) if img.ndim == 3 else img
    # Adaptive Gaussian threshold handles soft shadows from the phone
    # casting on the page far better than a single global threshold.
    binary = cv2.adaptiveThreshold(
        grey, 255,
        cv2.ADAPTIVE_THRESH_GAUSSIAN_C,
        cv2.THRESH_BINARY,
        blockSize=25,
        C=15,
    )
    # Tiny opening to remove pepper noise.
    binary = cv2.morphologyEx(binary, cv2.MORPH_OPEN, np.ones((2, 2), np.uint8))
    return binary
