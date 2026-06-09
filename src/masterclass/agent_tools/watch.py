from __future__ import annotations

import os
from typing import Any

from masterclass.core.models import SessionRef
from masterclass.storage.base import ObjectStorage
from ._common import run_ffmpeg_from_storage, session_key

WATCH_SCHEMA = {
    "type": "object",
    "properties": {
        "start_sec": {"type": "number", "description": "Clip start time in seconds"},
        "end_sec": {"type": "number", "description": "Clip end time in seconds (max ~10s of clip)"},
        "question": {"type": "string", "description": "Specific motion/technique question, e.g. 'how fast is the bow moving on the down-bow at this measure?'"},
        "max_height": {"type": "integer", "description": "Optional: downscale to this max height (default 480) to keep upload small"},
        "model": {"type": "string"},
    },
    "required": ["start_sec", "end_sec", "question"],
}
DESCRIPTION = (
    "PERCEPTUAL VIDEO: extract a short MP4 clip (≤10s) from the lesson video, hand it to Gemini, "
    "and ask a motion/technique question. Use this for things a single frame can't show: bow speed, "
    "vibrato motion, pedal-change timing, finger transitions, breath pacing, posture changes. "
    "args: {start_sec, end_sec, question, max_height?, model?}"
)


def watch(storage: ObjectStorage, session: SessionRef, args: dict[str, Any]) -> dict[str, Any]:
    api_key = os.environ.get("GEMINI_API_KEY", "").strip()
    if not api_key:
        return {"error": "GEMINI_API_KEY not set", "hint": "Set GEMINI_API_KEY to enable perceptual watching."}
    start = float(args["start_sec"]); end = float(args["end_sec"])
    if end <= start:
        return {"error": "end_sec must be > start_sec"}
    max_clip = float(os.environ.get("WATCH_MAX_CLIP_SEC", "10"))
    if end - start > max_clip:
        return {"error": f"clip too long ({end-start:.1f}s > WATCH_MAX_CLIP_SEC={max_clip}s). Tighten the window — short bursts read motion better."}
    question = str(args.get("question", "")).strip()
    if not question:
        return {"error": "question is required"}
    # Validate the window against the actual recording length. The teacher
    # sometimes guesses a timestamp past the end of the video; ffmpeg then emits
    # a degenerate (header-only) clip and Gemini returns an opaque 500. Fail with
    # an actionable message instead.
    from ._common import source_video_duration_sec
    duration = source_video_duration_sec(storage, session)
    if duration is not None:
        if start >= duration:
            return {"error": f"start_sec {start:.1f}s is past the end of the recording ({duration:.1f}s long). Re-check your timestamps."}
        if end > duration:
            end = duration
            if end - start < 0.4:
                return {"error": f"window collapses to <0.4s once clamped to the recording end ({duration:.1f}s). Pick an earlier window."}
    max_height = int(args.get("max_height") or 480)
    clip_name = f"clip_{int(start*1000):07d}_{int(end*1000):07d}_h{max_height}.mp4"
    clip_rel = f"artifacts/watch_clips/{clip_name}"
    clip_key = session_key(session, clip_rel)
    if storage.exists(clip_key):
        video_bytes = storage.read_bytes(clip_key)
    else:
        # Re-encode to a small h.264 mp4 with no audio for fast upload + Gemini compatibility.
        ff_args = [
            "-ss", f"{start:.3f}", "-to", f"{end:.3f}",
            "--",
            "-an",
            "-vf", f"scale=-2:'min({max_height},ih)'",
            "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p",
            "-movflags", "+faststart",
        ]
        video_bytes, err = run_ffmpeg_from_storage(storage, session, "input/source_video", clip_name, ff_args)
        if err:
            return {"error": err}
        storage.write_bytes(clip_key, video_bytes or b"", content_type="video/mp4")
    if not video_bytes:
        return {"error": "ffmpeg produced empty clip"}
    # A header-only / near-empty mp4 (a few hundred bytes) has no real frames —
    # Gemini 500s on it. This happens when the window is at/past the recording
    # end. Treat it as an actionable error rather than forwarding it.
    if len(video_bytes) < 2048:
        try:
            storage.delete_key(clip_key)  # don't cache the degenerate clip
        except Exception:
            pass
        tail = f" (recording is {duration:.1f}s long)" if duration is not None else ""
        return {"error": f"the {start:.1f}-{end:.1f}s window produced no real video frames{tail}. Re-check your timestamps and pick a window inside the recording."}
    try:
        from google import genai
        from google.genai import types
    except ImportError as exc:
        return {"error": f"google-genai not installed: {exc}"}
    model_name = args.get("model") or os.environ.get("GEMINI_MODEL", "gemini-2.5-flash")
    prompt = (
        "You are a music masterclass instructor reviewing a short video clip of a student playing. "
        "Watch carefully for MOTION cues that a single still frame cannot show: bow speed/pressure, "
        "vibrato rate and width, pedal-change timing, finger transitions, hand/wrist motion, posture shifts, breath pacing. "
        "Answer with specific, perceptually grounded observations. Distinguish what you SEE from what you INFER. "
        "Be concise (2-4 sentences). If the camera angle hides what would answer the question, say so plainly.\n\n"
        f"Question: {question}"
    )
    inline_limit = int(os.environ.get("WATCH_INLINE_BYTES", str(15 * 1024 * 1024)))
    from ._common import gemini_generate_with_retry
    try:
        if len(video_bytes) <= inline_limit:
            parts = [types.Part.from_bytes(data=video_bytes, mime_type="video/mp4"), prompt]
            transport = "inline"
        else:
            # Files API path for larger clips.
            import io as _io
            client = genai.Client(api_key=api_key)
            uploaded_file = client.files.upload(file=_io.BytesIO(video_bytes), config={"mime_type": "video/mp4"})
            parts = [uploaded_file, prompt]
            transport = "files_api"
        response = gemini_generate_with_retry(api_key, model_name, parts)
    except Exception as exc:
        return {"error": f"gemini call failed: {type(exc).__name__}: {exc}"}
    return {
        "window_sec": [start, end],
        "duration_sec": round(end - start, 2),
        "model": model_name,
        "question": question,
        "answer": (response.text or "").strip(),
        "clip_path": clip_rel,
        "clip_bytes": len(video_bytes),
        "transport": transport,
    }
