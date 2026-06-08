"""Regression test for inspect_intonation tool contract.

A 440 Hz sine should be reported as in-tune (~0 cents) against an
A4 (MIDI 69) expected pitch. The tool must accept both note-name
strings and MIDI ints (as strings) for ``expected_pitch``.
"""
from __future__ import annotations

import io

import numpy as np
from scipy.io import wavfile

from tests.conftest import tiny_audio_wav


def _write_audio(local_storage, session_store, tenant_ctx, freq_hz: float = 440.0):
    from masterclass.core.models import SessionRef, session_prefix
    ref = SessionRef(tenant_ctx.tenant_id, tenant_ctx.user_id, "intonation_session")
    audio_key = f"{session_prefix(ref)}/artifacts/audio.wav"
    local_storage.write_bytes(audio_key, tiny_audio_wav(freq_hz=freq_hz, duration_sec=2.0))
    return ref


def _two_tone_audio_wav(
    tones: list[tuple[float, float]],
    *,
    duration_sec: float = 1.0,
    sample_rate: int = 22050,
) -> bytes:
    n = int(round(duration_sec * sample_rate))
    t = np.arange(n) / sample_rate
    y = np.zeros(n, dtype=np.float32)
    for freq_hz, amplitude in tones:
        y += (amplitude * np.sin(2.0 * np.pi * freq_hz * t)).astype(np.float32)
    y = np.clip(y, -0.95, 0.95)
    buf = io.BytesIO()
    wavfile.write(buf, sample_rate, y)
    return buf.getvalue()


def test_inspect_intonation_in_tune_name_form(local_storage, session_store, tenant_ctx):
    from masterclass.agent_tools.inspect_intonation import inspect_intonation

    ref = _write_audio(local_storage, session_store, tenant_ctx, freq_hz=440.0)
    result = inspect_intonation(local_storage, ref, {"time_sec": 0.5, "expected_pitch": "A4"})

    assert "error" not in result, result
    assert result["expected_pitch_midi"] == 69
    assert result["expected_pitch_name"].startswith("A4"), result["expected_pitch_name"]
    assert abs(float(result["cents_off_score"])) < 5.0, (
        f"440 Hz sine should be ~0c off A4, got {result['cents_off_score']}c"
    )


def test_inspect_intonation_in_tune_midi_int_form(local_storage, session_store, tenant_ctx):
    from masterclass.agent_tools.inspect_intonation import inspect_intonation

    ref = _write_audio(local_storage, session_store, tenant_ctx, freq_hz=440.0)
    # MIDI int form must work just as well as the note-name form.
    result = inspect_intonation(local_storage, ref, {"time_sec": 0.5, "expected_pitch": "69"})

    assert "error" not in result, result
    assert result["expected_pitch_midi"] == 69
    assert abs(float(result["cents_off_score"])) < 5.0, (
        f"440 Hz sine should be ~0c off MIDI 69, got {result['cents_off_score']}c"
    )


def test_inspect_intonation_window_reports_unexpected_detected_note(local_storage, session_store, tenant_ctx):
    from masterclass.agent_tools.inspect_intonation import inspect_intonation
    from masterclass.core.models import SessionRef, session_prefix

    ref = SessionRef(tenant_ctx.tenant_id, tenant_ctx.user_id, "intonation_window_session")
    prefix = session_prefix(ref)
    local_storage.write_bytes(
        f"{prefix}/artifacts/audio.wav",
        _two_tone_audio_wav([(523.25, 0.35), (196.0, 0.25)], duration_sec=1.0),
    )
    local_storage.write_json(
        f"{prefix}/analysis/audio_truth_notes.json",
        {
            "notes": [
                {"performed_time_sec": 0.10, "pitches_midi": [72], "dwell_sec": 0.6, "amplitude": 0.8},
                {"performed_time_sec": 0.30, "pitches_midi": [55], "dwell_sec": 0.4, "amplitude": 0.5},
            ]
        },
    )

    result = inspect_intonation(
        local_storage,
        ref,
        {"start_sec": 0.0, "end_sec": 0.9, "expected_pitches": ["C5"]},
    )

    assert "error" not in result, result
    assert result["source"] == "basic_pitch+cqt"
    by_name = {note["note_name"]: note for note in result["detected_notes"]}
    assert "C5" in by_name, result
    assert "G3" in by_name, result
    assert by_name["C5"]["expected"] is True
    assert by_name["G3"]["expected"] is False
    assert "flag" in by_name["G3"]
    assert "G3" in result["unexpected_notes"]
    assert abs(float(by_name["C5"]["cents_off"])) < 25.0
