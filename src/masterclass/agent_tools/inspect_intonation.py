"""Tool: measure intonation for all transcribed notes in a time window."""
from __future__ import annotations

from typing import Any

from masterclass.core.models import SessionRef
from masterclass.storage.base import ObjectStorage
from ._common import load_audio, read_json


INSPECT_INTONATION_SCHEMA = {
    "type": "object",
    "properties": {
        "start_sec": {"type": "number", "description": "window start time in performed audio seconds"},
        "end_sec": {"type": "number", "description": "window end time in performed audio seconds"},
        "expected_pitches": {
            "type": "array",
            "items": {"type": "string"},
            "description": "score-expected pitches in this window as MIDI strings or note names like 'C5'",
        },
        "time_sec": {"type": "number", "description": "legacy performed time; analyzes [time_sec - 0.05, time_sec + 0.35]"},
        "expected_pitch": {
            "type": "string",
            "description": "legacy single score-expected pitch as MIDI string or note name like 'C5'",
        },
        "window_ms": {"type": "number", "description": "per-note averaging window for CQT refine, default 200 ms"},
    },
}

DESCRIPTION = (
    "Measure intonation across a TIME WINDOW (e.g. a whole chord/note): returns every detected note in the window "
    "with its onset, fine tuning (cents off equal temperament), and amplitude, flagging notes NOT in the expected "
    "set as likely-extraneous (string crossing / bow catching an adjacent open string / sympathetic resonance). "
    "Use a window covering the note or chord BEFORE any 'sharp/flat by N cents' claim, and check the target pitch "
    "is actually among the detected notes. args: {start_sec, end_sec, expected_pitches?[]} "
    "(or legacy {time_sec, expected_pitch})."
)

_HOP = 512
_FMIN_NOTE = "C2"
_BASE_MIDI = 36
_BPO = 60
_N_BINS = _BPO * 7
_INTERPRETATION = (
    "Each detected note is an independently transcribed fundamental with its own onset; cents_off is deviation "
    "from equal temperament (|cents_off| < 15 means in tune). A note flagged unexpected (not in expected_pitches), "
    "especially with a distinct onset, is likely an EXTRANEOUS sound - a string crossing, the bow catching an "
    "adjacent open string, or sympathetic resonance - NOT the target note played out of tune. Before calling a "
    "target pitch sharp/flat, confirm a detected note actually MATCHES that pitch; if an unexpected note appears, "
    "consider the watch tool to see whether the bow is catching an adjacent string."
)


def _coerce_midi(value: Any) -> int | None:
    if isinstance(value, int):
        return value
    if isinstance(value, float):
        return int(round(value))
    if isinstance(value, str):
        s = value.strip()
        if not s:
            return None
        if s.lstrip("-").isdigit():
            return int(s)
        import re
        m = re.match(r"^([A-Ga-g])([#b]?)(-?\d+)$", s)
        if not m:
            return None
        letter, accidental, octv = m.group(1).upper(), m.group(2), int(m.group(3))
        base = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}[letter]
        if accidental == "#":
            base += 1
        elif accidental == "b":
            base -= 1
        return base + (octv + 1) * 12
    return None


def _midi_name_ascii(midi: int) -> str:
    names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"]
    return f"{names[int(midi) % 12]}{int(midi) // 12 - 1}"


def _round_or_none(value: float | None, ndigits: int) -> float | None:
    return None if value is None else round(float(value), ndigits)


def _parse_window(args: dict[str, Any]) -> tuple[float | None, float | None, str | None]:
    if args.get("start_sec") is not None or args.get("end_sec") is not None:
        if args.get("start_sec") is None or args.get("end_sec") is None:
            return None, None, "provide both start_sec and end_sec (or time_sec)"
        try:
            start = float(args["start_sec"])
            end = float(args["end_sec"])
        except (TypeError, ValueError):
            return None, None, "start_sec and end_sec must be numbers"
    elif args.get("time_sec") is not None:
        try:
            t = float(args["time_sec"])
        except (TypeError, ValueError):
            return None, None, "time_sec must be a number"
        start = t - 0.05
        end = t + 0.35
    else:
        return None, None, "provide start_sec+end_sec (or time_sec)"

    if end <= start:
        return None, None, "end_sec must be greater than start_sec"
    return max(0.0, start), end, None


def _parse_expected_pitches(args: dict[str, Any]) -> tuple[list[int], str | None]:
    raw = args.get("expected_pitches")
    if raw is None and args.get("expected_pitch") is not None:
        raw = [args.get("expected_pitch")]
    if raw is None:
        return [], None
    if not isinstance(raw, list):
        return [], "expected_pitches must be an array of MIDI strings or note names"

    out: list[int] = []
    for item in raw:
        midi = _coerce_midi(item)
        if midi is None:
            return [], f"expected pitch {item!r} must be a MIDI integer or note name like 'C5'"
        out.append(int(midi))
    return out, None


def _build_cqt(y: Any, sr: int) -> tuple[Any, Any]:
    import librosa
    import numpy as np

    fmin = librosa.note_to_hz(_FMIN_NOTE)
    cqt = np.abs(librosa.cqt(y, sr=sr, hop_length=_HOP, fmin=fmin, n_bins=_N_BINS, bins_per_octave=_BPO))
    cqt_times = librosa.frames_to_time(np.arange(cqt.shape[1]), sr=sr, hop_length=_HOP)
    return cqt, cqt_times


def _window_profile(cqt: Any, cqt_times: Any, t0: float, t1: float) -> tuple[Any | None, str | None]:
    import numpy as np

    f_lo = max(0, int(np.searchsorted(cqt_times, t0, side="left")))
    f_hi = min(int(np.searchsorted(cqt_times, t1, side="right")), cqt.shape[1])
    if f_hi <= f_lo:
        return None, "time out of audio range"

    profile = cqt[:, f_lo:f_hi].mean(axis=1)
    if profile.max() <= 0:
        return None, "no energy in window"
    return profile, None


def _peak_near_midi(profile: Any, midi: int, n_bins: int, bpo: int, search_cents: float = 50.0) -> dict[str, float | int | str]:
    import numpy as np

    cents_per_bin = 1200.0 / bpo
    expected_bin_f = (midi - _BASE_MIDI) * (bpo / 12.0)
    expected_bin = int(round(expected_bin_f))
    if expected_bin < 0 or expected_bin >= n_bins:
        return {"error": f"expected_pitch {midi} out of CQT range"}

    search_bins = int(round(search_cents / cents_per_bin))
    lo = max(0, expected_bin - search_bins)
    hi = min(n_bins, expected_bin + search_bins + 1)
    local = profile[lo:hi]
    if local.max() <= 0:
        return {"error": "no energy near expected pitch"}

    peak_bin = lo + int(np.argmax(local))
    if 0 < peak_bin < n_bins - 1:
        a = profile[peak_bin - 1]
        b = profile[peak_bin]
        c = profile[peak_bin + 1]
        denom = a - 2 * b + c
        offset = 0.5 * (a - c) / denom if denom != 0 else 0.0
        offset = max(-1.0, min(1.0, float(offset)))
    else:
        offset = 0.0

    peak_bin_f = peak_bin + offset
    cents_off = (peak_bin_f - expected_bin_f) * cents_per_bin
    profile_db = 20.0 * np.log10(np.maximum(profile, 1e-9))
    profile_db -= profile_db.max()
    return {
        "expected_bin": expected_bin,
        "expected_bin_f": expected_bin_f,
        "peak_bin": peak_bin,
        "cents_off": float(cents_off),
        "peak_rel_db": float(profile_db[peak_bin]),
        "expected_pitch_energy_rel_db": float(profile_db[expected_bin]),
    }


def _refine_cents(
    cqt: Any,
    cqt_times: Any,
    midi: int,
    t0: float,
    t1: float,
    n_bins: int = _N_BINS,
    bpo: int = _BPO,
) -> tuple[float | None, float | None]:
    profile, error = _window_profile(cqt, cqt_times, t0, t1)
    if error is not None or profile is None:
        return None, None
    peak = _peak_near_midi(profile, midi, n_bins, bpo)
    if "error" in peak:
        return None, None
    return float(peak["cents_off"]), float(peak["peak_rel_db"])


def _legacy_pitch_report(
    cqt: Any,
    cqt_times: Any,
    start: float,
    end: float,
    expected_midi: int,
    window_ms: float,
    time_sec: float | None = None,
) -> dict[str, Any]:
    import numpy as np

    profile, error = _window_profile(cqt, cqt_times, start, end)
    if error is not None or profile is None:
        return {"error": error or "no energy in window"}

    peak = _peak_near_midi(profile, expected_midi, _N_BINS, _BPO)
    if "error" in peak:
        return {"error": str(peak["error"])}

    cents_per_bin = 1200.0 / _BPO
    expected_bin_f = float(peak["expected_bin_f"])
    expected_bin = int(peak["expected_bin"])
    wider_lo = max(0, expected_bin - int(round(150.0 / cents_per_bin)))
    wider_hi = min(_N_BINS, expected_bin + int(round(150.0 / cents_per_bin)) + 1)
    wider = profile[wider_lo:wider_hi]
    wider_peak_bin = wider_lo + int(np.argmax(wider))
    wider_cents_off = (wider_peak_bin - expected_bin_f) * cents_per_bin

    out: dict[str, Any] = {
        "window_sec": [round(float(start), 3), round(float(end), 3)],
        "window_ms": window_ms,
        "expected_pitch_midi": expected_midi,
        "expected_pitch_name": _midi_name_ascii(expected_midi),
        "cents_off_score": round(float(peak["cents_off"]), 1),
        "peak_rel_db": round(float(peak["peak_rel_db"]), 1),
        "expected_pitch_energy_rel_db": round(float(peak["expected_pitch_energy_rel_db"]), 1),
        "wider_search_cents_off": round(float(wider_cents_off), 1),
    }
    if time_sec is not None:
        out["time_sec"] = round(float(time_sec), 3)
    return out


def _load_basic_pitch_entries(storage: ObjectStorage, session: SessionRef, start: float, end: float) -> list[dict[str, Any]]:
    data = read_json(storage, session, "analysis/audio_truth_notes.json", None)
    if isinstance(data, dict):
        notes = data.get("notes")
    else:
        notes = data
    if not isinstance(notes, list):
        return []

    entries: list[dict[str, Any]] = []
    for note in notes:
        if not isinstance(note, dict):
            continue
        try:
            onset = float(note.get("performed_time_sec"))
        except (TypeError, ValueError):
            continue
        if onset < start - 0.02 or onset > end:
            continue

        pitches = note.get("pitches_midi") or []
        if isinstance(pitches, (int, float, str)):
            pitches = [pitches]
        try:
            dwell = float(note.get("dwell_sec", max(0.0, end - onset)))
        except (TypeError, ValueError):
            dwell = max(0.0, end - onset)
        try:
            amplitude = float(note.get("amplitude", 0.0))
        except (TypeError, ValueError):
            amplitude = 0.0

        for pitch in pitches:
            midi = _coerce_midi(pitch)
            if midi is None:
                continue
            entries.append({
                "onset": onset,
                "midi": int(midi),
                "dwell": max(0.0, dwell),
                "amplitude": amplitude,
            })
    return entries


def _matches_expected(midi: int, expected_midis: list[int]) -> bool:
    return any(abs(int(midi) - int(expected)) <= 1 for expected in expected_midis)


def _cqt_peak_fallback(cqt: Any, cqt_times: Any, start: float, end: float) -> list[dict[str, Any]]:
    import numpy as np
    from scipy.signal import find_peaks

    profile, error = _window_profile(cqt, cqt_times, start, end)
    if error is not None or profile is None:
        return []

    profile_db = 20.0 * np.log10(np.maximum(profile, 1e-9))
    profile_db -= profile_db.max()
    peaks, _ = find_peaks(profile_db, height=-30.0, distance=int(_BPO * 0.5))
    out: list[dict[str, Any]] = []
    for p in sorted(peaks, key=lambda idx: -profile_db[idx])[:12]:
        midi_float = _BASE_MIDI + p * 12.0 / _BPO
        midi = int(round(midi_float))
        out.append({
            "onset_sec": round(float(start), 3),
            "note_name": _midi_name_ascii(midi),
            "midi": midi,
            "cents_off": round(float((midi_float - midi) * 100.0), 1),
            "dwell_sec": round(float(end - start), 3),
            "amplitude": None,
            "rel_db": round(float(profile_db[p]), 1),
        })
    return out


def inspect_intonation(storage: ObjectStorage, session: SessionRef, args: dict[str, Any]) -> dict[str, Any]:
    start, end, window_error = _parse_window(args)
    if window_error is not None or start is None or end is None:
        return {"error": window_error or "provide start_sec+end_sec (or time_sec)"}

    try:
        window_ms = float(args.get("window_ms", 200.0))
    except (TypeError, ValueError):
        return {"error": "window_ms must be a number"}
    if window_ms <= 0:
        return {"error": "window_ms must be positive"}
    expected_midis, expected_error = _parse_expected_pitches(args)
    if expected_error is not None:
        return {"error": expected_error}
    single_expected_midi = expected_midis[0] if len(expected_midis) == 1 else None

    y, sr = load_audio(storage, session)
    cqt, cqt_times = _build_cqt(y, sr)

    raw_entries = _load_basic_pitch_entries(storage, session, start, end)
    if not raw_entries:
        result: dict[str, Any] = {
            "window_sec": [round(float(start), 3), round(float(end), 3)],
            "source": "cqt_fallback",
            "detected_notes": [],
            "interpretation": _INTERPRETATION,
        }
        if expected_midis:
            result["expected_pitches"] = [_midi_name_ascii(midi) for midi in expected_midis]
        if single_expected_midi is not None:
            legacy = _legacy_pitch_report(
                cqt,
                cqt_times,
                start,
                end,
                single_expected_midi,
                window_ms,
                float(args["time_sec"]) if args.get("time_sec") is not None else None,
            )
            if "error" in legacy:
                result.update(legacy)
                return result
            result.update(legacy)
            result["detected_notes"] = [{
                "onset_sec": round(float(start), 3),
                "note_name": _midi_name_ascii(single_expected_midi),
                "midi": single_expected_midi,
                "cents_off": result["cents_off_score"],
                "dwell_sec": round(float(end - start), 3),
                "amplitude": None,
                "rel_db": result.get("peak_rel_db"),
                "expected": True,
            }]
            result["expected_found"] = [_midi_name_ascii(single_expected_midi)]
            result["expected_missing"] = []
            result["unexpected_notes"] = []
        else:
            result["detected_notes"] = _cqt_peak_fallback(cqt, cqt_times, start, end)
            if expected_midis:
                unexpected_names: list[str] = []
                for row in result["detected_notes"]:
                    expected = _matches_expected(int(row["midi"]), expected_midis)
                    row["expected"] = expected
                    if not expected:
                        row["flag"] = (
                            "unexpected - possible extraneous sound (string crossing / bow catching an adjacent "
                            "string / sympathetic resonance)"
                        )
                        if row["note_name"] not in unexpected_names:
                            unexpected_names.append(str(row["note_name"]))
                expected_found_midis = [
                    midi for midi in expected_midis
                    if any(_matches_expected(int(row["midi"]), [midi]) for row in result["detected_notes"])
                ]
                result["expected_found"] = [_midi_name_ascii(midi) for midi in expected_found_midis]
                result["expected_missing"] = [
                    _midi_name_ascii(midi) for midi in expected_midis if midi not in expected_found_midis
                ]
                result["unexpected_notes"] = unexpected_names
        return result

    refine_window_sec = window_ms / 1000.0
    detected_notes: list[dict[str, Any]] = []
    for entry in raw_entries:
        onset = float(entry["onset"])
        midi = int(entry["midi"])
        dwell = float(entry["dwell"])
        amplitude = float(entry["amplitude"])
        t1 = min(onset + min(dwell if dwell > 0 else refine_window_sec, refine_window_sec), end + 0.1)
        if t1 <= onset:
            t1 = min(onset + refine_window_sec, end + 0.1)
        cents_off, rel_db = _refine_cents(cqt, cqt_times, midi, onset, t1, _N_BINS, _BPO)
        row: dict[str, Any] = {
            "onset_sec": round(onset, 3),
            "note_name": _midi_name_ascii(midi),
            "midi": midi,
            "cents_off": _round_or_none(cents_off, 1),
            "dwell_sec": round(dwell, 3),
            "amplitude": round(amplitude, 4),
            "rel_db": _round_or_none(rel_db, 1),
        }
        if expected_midis:
            expected = _matches_expected(midi, expected_midis)
            row["expected"] = expected
            if not expected:
                row["flag"] = (
                    "unexpected - possible extraneous sound (string crossing / bow catching an adjacent string / "
                    "sympathetic resonance)"
                )
        detected_notes.append(row)

    detected_notes.sort(key=lambda row: (float(row["onset_sec"]), -float(row["amplitude"] or 0.0)))
    detected_notes = detected_notes[:12]

    result = {
        "window_sec": [round(float(start), 3), round(float(end), 3)],
        "source": "basic_pitch+cqt",
        "detected_notes": detected_notes,
        "interpretation": _INTERPRETATION,
    }

    if expected_midis:
        expected_names = [_midi_name_ascii(midi) for midi in expected_midis]
        expected_found_midis = [
            midi for midi in expected_midis
            if any(_matches_expected(int(row["midi"]), [midi]) for row in detected_notes)
        ]
        expected_missing_midis = [midi for midi in expected_midis if midi not in expected_found_midis]
        unexpected_names: list[str] = []
        for row in detected_notes:
            if row.get("expected") is False and row["note_name"] not in unexpected_names:
                unexpected_names.append(str(row["note_name"]))
        result.update({
            "expected_pitches": expected_names,
            "expected_found": [_midi_name_ascii(midi) for midi in expected_found_midis],
            "expected_missing": [_midi_name_ascii(midi) for midi in expected_missing_midis],
            "unexpected_notes": unexpected_names,
        })

    if single_expected_midi is not None:
        candidates = [
            row for row in detected_notes
            if abs(int(row["midi"]) - single_expected_midi) <= 1 and row.get("cents_off") is not None
        ]
        candidates.sort(key=lambda row: (abs(int(row["midi"]) - single_expected_midi), float(row["onset_sec"])))
        result["expected_pitch_midi"] = single_expected_midi
        result["expected_pitch_name"] = _midi_name_ascii(single_expected_midi)
        legacy = _legacy_pitch_report(
            cqt,
            cqt_times,
            start,
            end,
            single_expected_midi,
            window_ms,
            float(args["time_sec"]) if args.get("time_sec") is not None else None,
        )
        if "error" not in legacy:
            result.update({
                "peak_rel_db": legacy["peak_rel_db"],
                "expected_pitch_energy_rel_db": legacy["expected_pitch_energy_rel_db"],
                "wider_search_cents_off": legacy["wider_search_cents_off"],
            })
            if args.get("time_sec") is not None:
                result["time_sec"] = legacy["time_sec"]
        if candidates:
            result["cents_off_score"] = candidates[0]["cents_off"]
        elif "error" not in legacy:
            result["cents_off_score"] = legacy["cents_off_score"]

    return result
