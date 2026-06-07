"""Regression: OMR phantom-empty measures must not renumber the printed score.

Audiveris sometimes fails to transcribe a real measure (0 notes/rests). The
visual-layout pipeline used to drop it and recount the survivors 1..N, shifting
every following measure down by one (app measure N == printed measure N+1 for the
rest of the movement). That desynced the score highlight + teacher bar references
from the matcher pipeline (``score_reading.load_score_notes_from_musicxml``), which
already preserves printed numbering by injecting wildcard ghost notes.

The fix keeps a full-width but note-less *interior* measure as a note-less
placeholder so printed numbering is preserved. These tests pin that behaviour.
"""
from __future__ import annotations

from masterclass.engine import score_layout_from_musicxml as L


def _measure(number: int, *, pitch: str | None = "C", octave: int = 4, attrs: bool = False) -> str:
    head = (
        '<attributes><divisions>4</divisions>'
        '<time><beats>4</beats><beat-type>4</beat-type></time></attributes>'
        if attrs
        else ""
    )
    if pitch is None:
        body = ""  # phantom empty measure: no notes, no rests
    else:
        body = (
            f"<note><pitch><step>{pitch}</step><octave>{octave}</octave></pitch>"
            "<duration>16</duration><voice>1</voice></note>"
        )
    return f'<measure number="{number}">{head}{body}</measure>'


def _mxl_with_interior_empty_m4() -> bytes:
    measures = "".join(
        [
            _measure(1, pitch="C", attrs=True),
            _measure(2, pitch="D"),
            _measure(3, pitch="E"),
            _measure(4, pitch=None),  # Audiveris read 0 notes here
            _measure(5, pitch="F"),
            _measure(6, pitch="G"),
            _measure(7, pitch="A"),
        ]
    )
    return (
        '<?xml version="1.0"?>'
        '<score-partwise version="3.1"><part-list><score-part id="P1"/></part-list>'
        f'<part id="P1">{measures}</part></score-partwise>'
    ).encode("utf-8")


def test_interior_empty_measure_kept_as_placeholder_preserves_numbering():
    measures, _systems, _meta = L._parse_document(_mxl_with_interior_empty_m4(), number_offset=0)
    resurrected = L._resurrect_unread_interior_measures(measures)
    L._assign_movements(measures)

    assert resurrected == 1
    valid = [m for m in measures if m.valid]
    # All 7 printed measures survive; none are renumbered away.
    assert len(valid) == 7
    by_app = {m.movement_measure: m for m in valid}
    # The crux: app measure number == printed/xml number, with no off-by-one.
    for app_number, measure in by_app.items():
        assert int(measure.xml_number) == app_number, (
            f"app m.{app_number} != printed m.{measure.xml_number}"
        )
    # Measure 4 is the note-less placeholder; everything else has notes.
    assert by_app[4].note_less is True and by_app[4].note_count == 0
    assert all(by_app[n].note_count > 0 for n in (1, 2, 3, 5, 6, 7))


def test_trailing_empty_measure_not_resurrected():
    """A note-less measure with no valid successor is a phantom, not a real bar."""
    measures = "".join(
        [
            _measure(1, pitch="C", attrs=True),
            _measure(2, pitch="D"),
            _measure(3, pitch=None),  # trailing phantom at piece end
        ]
    )
    xml = (
        '<?xml version="1.0"?>'
        '<score-partwise version="3.1"><part-list><score-part id="P1"/></part-list>'
        f'<part id="P1">{measures}</part></score-partwise>'
    ).encode("utf-8")
    records, _systems, _meta = L._parse_document(xml, number_offset=0)
    resurrected = L._resurrect_unread_interior_measures(records)
    assert resurrected == 0
    assert [m for m in records if m.valid][-1].xml_number == "2"
