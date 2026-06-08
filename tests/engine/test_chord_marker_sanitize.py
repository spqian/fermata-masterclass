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


def test_detect_chord_names_finds_real_names():
    from masterclass.engine.teach_lesson import _detect_chord_names as d
    assert d("down to the F major chord") == ["F major"]
    assert d("a B diminished 7th chord") == ["B diminished 7th"]
    assert d("shift to Eb major then C minor") == ["Eb major", "C minor"]
    assert d("the F-sharp diminished 7 suspension") == ["F-sharp diminished 7"]


def test_detect_chord_names_ignores_english_and_quality_only():
    from masterclass.engine.teach_lesson import _detect_chord_names as d
    # ordinary English use of major/minor must not be flagged
    assert d("a minor adjustment to the bow") == []
    assert d("the major themes return") == []
    assert d("a minor third higher") == []
    # quality without a root is not a name
    assert d("this dominant 7th feeling") == []


def test_normalize_flags_ungrounded_chord_name_only():
    comments = _normalize_comments([
        {"id": "g1", "text": "down to the F major chord", "provenance": ["perception"]},
        {"id": "g2", "text": "the B diminished 7th", "provenance": ["perception", "tool:identify_chord(notes=['B3','D4','F4','G#4'])"]},
    ])
    by_id = {c["id"]: c for c in comments}
    assert by_id["g1"].get("ungrounded_chord_names") == ["F major"]
    assert by_id["g2"].get("ungrounded_chord_names") is None
