"""Defensive test: leftover Pass-1 chord markers are unwrapped before display."""
from __future__ import annotations

from masterclass.engine.teach_lesson import _normalize_comments, _strip_chord_markers


def test_strip_chord_markers_unwraps_to_plain_name():
    assert _strip_chord_markers("This [chord: D minor] opens.") == "This D minor opens."
    assert _strip_chord_markers("[chord:Bb major]") == "Bb major"
    assert _strip_chord_markers(
        "from [chord: D minor] to [chord: Eb diminished 7]"
    ) == "from D minor to Eb diminished 7"


def test_strip_chord_markers_noop_without_marker():
    assert _strip_chord_markers("a dark, dissonant chord") == "a dark, dissonant chord"
    assert _strip_chord_markers("") == ""


def test_normalize_comments_strips_markers_in_summary_and_text():
    comments = _normalize_comments([
        {"id": "g_001", "summary": "Voice the [chord: D minor] top", "text": "The [chord: D minor] needs a singing top."}
    ])
    assert comments[0]["summary"] == "Voice the D minor top"
    assert comments[0]["text"] == "The D minor needs a singing top."
