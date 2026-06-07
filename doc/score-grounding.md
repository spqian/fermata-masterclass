# Score Grounding Rearchitecture

How we establish reliable ground truth about *what is written in the score*, so
the AI teacher (and the deterministic intonation/rhythm analysis) reason from
fact, not from an error-prone automated transcription. This is the product's core
value: **grounded truth**. If grounding is wrong, the teacher teaches garbage and
we lose credibility instantly.

Status: **design / agreed direction** (decisions captured from the team). Not yet
implemented except where noted.

---

## 1. The problem (root cause)

We treat a **single Audiveris OMR pass as ground truth**, present it to the model
as fact, give it **no way to verify against the actual page**, and the model
**doubles down** when challenged (inventing "edition differences").

Two *distinct* defects, both real, found in Bach BWV 1001 Adagio m.13:

| Defect | Example | Layer |
|---|---|---|
| **Pitch/accidental OMR error** | Score chord A3+**Gb4**+**Eb5** (MIDI 57,66,75); Audiveris read A3+**G4**+**E5** (57,**67**,**76**) — both upper notes a semitone high (dropped flats). | OMR accuracy |
| **Ornament data loss** | Teacher claimed a "trill on G5" that isn't there. The MusicXML has `<trill-mark>`, but our parser (`score_reading.load_score_notes_from_musicxml`) extracts pitch only and **discards all ornaments/ties/articulations**, so the teacher has no ornament ground truth and guesses. | Parser fidelity |

Compounding factors:
- **Chat ships no score image** (`teach_chat.py:298` — "score page images are NOT
  included inline"). On follow-ups the model literally cannot look at the page,
  so it can't catch its own error even when the student points it out.
- The OMR errors also silently corrupt **intonation analysis** (comparing the
  player's Eb against a score "E").

---

## 2. Decisions (what we will and won't do)

- **No canonical-edition / MIDI fetch.** Tried before; MIDI/edition quality and
  searchability are too variable to rely on. The score the *user uploaded* is the
  authority.
- **Two-pass score reading:** Audiveris (pass 1) → **Gemini Vision verification**
  (pass 2) that checks the OMR output against the image and corrects it.
- **Verification, not generation.** Whole-page OMR by a VLM fails (we proved this:
  see `doc/decisions.md`). But **confirming/correcting a candidate reading on a
  small measure crop** ("is this note Eb or E? is there a trill?") is a far easier
  task that VLMs do well. The whole architecture leans on *verification of a
  candidate*, never *transcription from scratch*.
- **Token-conscious image use.** Don't ship full page images on every turn. The
  teacher reads a **measure/system crop on demand, only before making a note-level
  claim** (and the ingest pass verifies offline, amortized across takes).
- **Confidence + provenance** on every note; low-confidence is flagged, never
  presented as fact.
- **Human-in-the-loop correction: deferred.** We can't expect students/teachers to
  proofread MusicXML without an excellent UI. Keep in back pocket.
- **Parser fidelity:** stop discarding ornaments/ties/articulations.

---

## 3. Target architecture

### 3.1 The `VerifiedScore` artifact (new ground truth)

Replace the raw OMR note list as the teacher's source of truth with a
**VerifiedScore** built by corroboration, carrying provenance + confidence:

```jsonc
// per masterclass: reference/verified_score.json
{
  "schema_version": 1,
  "notes": [
    {
      "note_id": "m13_b1.00_A3+Gb4+Eb5",
      "measure": 13, "beat_in_bar": 1.0,
      "names": ["A3", "Gb4", "Eb5"], "pitch_midi": [57, 66, 75],
      "ornaments": ["trill"],            // NEW: parsed + VLM-verified
      "ties": [...], "articulations": [...],
      "provenance": "vlm_corrected",     // audiveris | vlm_verified | vlm_corrected
      "confidence": "high",              // high | medium | low
      "omr_reading": [57, 67, 76]        // what Audiveris said, when corrected
    }
  ],
  "_meta": { "verifier_model": "...", "verified_measures": [...], "cost_usd": ... }
}
```

Built by:
1. **Audiveris OMR** → candidate notes + layout + bar bboxes (already have this).
2. **Parser fidelity pass** → also extract ornaments/ties/articulations from the
   MusicXML (currently dropped).
3. **Gemini Vision verification pass** → per **system** (a few bars: legible crop,
   uses the bar bboxes we now compute), send the crop + the candidate reading and
   ask the model to confirm/correct each note's pitch, accidental, and ornaments,
   with a confidence. Merge corrections; record provenance + `omr_reading`.

Cost control: verify **per system** (small legible crops, not whole page);
**cache** results on the masterclass so all takes reuse them; optionally verify
**lazily** (played range first, expand as more ranges are played). A masterclass
is reused across many lessons, so ingest-time verification amortizes well.

### 3.2 Teach-time verification loop (the `read_score` tool)

A new agent tool, the score analog of `listen`/`watch`:

```
read_score(measure | system) -> high-resolution crop image of that region
```

- Uses the bar/system bboxes to crop precisely from the page raster.
- Available to the teacher in **both** the initial lesson and **chat**.
- **Prompt rule:** *Before asserting any specific pitch, accidental, or ornament
  for a measure, you MUST call `read_score` and read it from the image. The note
  inventory is an automated transcription that errs on accidentals and ornaments;
  treat the IMAGE as ground truth. If the image and inventory disagree, or the
  student flags a discrepancy, re-read the image and correct — never invent
  "edition differences."*
- On-demand → token-efficient: images are fetched only when a note-level claim is
  being made, not shipped every turn.

### 3.3 Confidence-aware inventory + honest prompt

- The note inventory (`prompt_inventory.build_score_note_inventory`) renders
  confidence/provenance: `A3 (high) · Gb4 (LOW — verify) · Eb5 (corroborated)`.
- System instruction establishes the trust hierarchy (image > inventory),
  mandates `read_score` before note claims, and requires calibrated uncertainty
  over confident wrongness. Distinguish observation (image/measurement) vs
  inference vs memory; never present memory as a score fact.

---

## 4. Why this fixes the two bugs

- m.13 accidentals: the ingest VLM pass crops m.13, sees the flats, corrects
  76→75 / 67→66, marks them verified. Even if it slipped through, the teacher must
  `read_score(13)` before claiming "E5" and would read Eb5. Intonation analysis
  now compares against the correct Eb.
- Phantom trill: ornaments are parsed (no longer discarded) and VLM-verified, so
  the teacher knows exactly which note carries the trill — and must look before
  asserting it.

---

## 5. Phasing

**Phase 0 — Credibility fix (days, no upstream rebuild):**
- Parse ornaments/ties/articulations from MusicXML into the inventory (stop the
  data loss).
- `read_score(measure|system)` tool (crop from raster via bboxes) + prompt rule;
  wire into initial lesson **and** chat.
- Trust-hierarchy + honesty in the teacher/chat system instruction.
- Confidence/provenance plumbing (scaffold fields; start with Audiveris glyph
  confidence + "low" for any note with an accidental until the VLM pass lands).

**Phase 1 — The upstream fix (the real grounding):**
- Ingest-time **Gemini Vision verification pass** → `VerifiedScore` with
  per-note corrections + confidence; per-system crops, cached on the masterclass.
- Rebuild the note inventory **and** intonation reference from `VerifiedScore`.

**Phase 2 — Robustness & quality:**
- Multi-engine OMR (e.g. oemer) as a second candidate for disagreement detection.
- OMR error-rate **regression suite** on a few known-correct scores.
- Verified-score cache keyed by piece; corrections compound.
- Human-in-the-loop correction UI (deferred until the UX is right).

---

## 6. Guiding principle

> Never feed the model a single uncorroborated automated reading as fact.
> Verify a *candidate* reading against the original image (offline at ingest, and
> on-demand at teach time), attach confidence + provenance, and keep the image in
> the loop. Verification is reliable where transcription is not.

---

## 7. Open questions

1. Verification granularity: per-system (legible, ~74 calls for a 7-page sonata)
   vs per-measure (more calls, tighter crops). Start per-system.
2. Eager (whole piece at ingest) vs lazy (played range per lesson, cached)
   verification — cost vs latency. Likely lazy-first, then backfill.
3. Which model for the verification pass (Pro vision vs a cheaper vision model);
   measure accuracy on a held-out set of known-correct measures.
4. How to display confidence/corrections to the user (ties into the deferred
   human-in-the-loop UI and the new full-page player overlays).
