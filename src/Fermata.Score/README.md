# Fermata.Score

Register with `services.AddFermataScore()` and provide `IObjectStorage` and
`IGeminiClient`. Configure `ScoreOptions` through the host's options registration.
Install Poppler (`pdftoppm`) for PDF uploads. Preparation prefers homr (Python/ONNX,
no Java) from `HomrPath` (`HOMR_PATH`), `PATH`, or
`%USERPROFILE%\.fermata-tools\homr\Scripts\homr.exe`. `HomrTimeoutSeconds` (300)
and `HomrConcurrency` (2) control page recognition. Homr's `imgpos` comments
anchor bar geometry; pages without coordinates use visual layout. Without homr,
preparation tries optional Audiveris 5.6.2 and its Java runtime, then visual
layout alone. If preparation produces no symbolic notes, verification
reads the page PNGs with `ScoreOptions.VerifierModel` (default `gemini-4-carbon`)
to refine the detected layout and extract notes for audio alignment. If the
model finds no usable music systems, verification keeps the detected layout.
`AudiverisHome` and `JavaHome` fall back to `AUDIVERIS_HOME` and `JAVA_HOME`;
`PdftoppmPath` defaults to `pdftoppm` on `PATH`. Preparation needs a writable
working directory for its per-run staging files.

Attach a PDF under `reference/score_pdf`, or attach individual images under
`reference/score_photos/` with zero-padded names in page order. Generated pages,
MusicXML, preparation metadata and verified notes use the masterclass `reference/`
namespace. For multi-page homr output, raw MusicXML is saved per page under
`reference/score_pages/` rather than as one score document. Bounding boxes and bar boundaries in preparation metadata are
page-relative; note highlights in the score map are system-relative. Pages and
system indices are one-based; staff indices are zero-based. Verification reuses
already verified notes, and keeps the original note ID even after a correction.
