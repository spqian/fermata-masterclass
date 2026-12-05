# Fermata Audio

Register the audio services with `services.AddFermataAudio()`. Configure
`AudioOptions.ModelsDirectory` to override the `models` directory beside the
application. Each model is optional and is loaded on first use:

| File | Expected export | Without the file |
| --- | --- | --- |
| `basic_pitch.onnx` | Spotify ICASSP 2022, 22.05 kHz waveform input, note/onset/contour outputs | STFT peak transcription |
| `pti.onnx` | ByteDance note model, 16 kHz waveform input, frame/onset/offset/velocity outputs | Basic Pitch or its STFT fallback |
| `swiftf0.onnx` | SwiftF0 waveform export, 16 kHz `audio` with scalar `fmin`/`fmax`, `pitch` and `confidence` outputs | YIN |

`TranscribedNote.PitchBends` uses semitones relative to the note's MIDI pitch.
Basic Pitch retains independent bend tracks for simultaneous notes. An
installed but invalid or incompatible ONNX model reports an error rather than
silently switching to the fallback.

The Core intonation DTO stores count, median, mean and standard deviation by
pitch class. Use `HybridIntonationAnalyzer.GetPitchClassDistributions(result)`
for P10, P90 and their difference. Exactly coincident partials are not
independent pitch evidence; the polyphonic estimator looks for other
harmonics of the upper note.

The Core voicing interface does not take an instrument profile. Its default
entry point uses multiple score staves as a keyboard proxy. When the profile
is known, use the `VoicingAnalyzer` overload that accepts it, particularly for
single-staff keyboard scores or multi-staff non-keyboard scores.
