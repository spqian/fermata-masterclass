using System.Text;
using Fermata.Audio.Dsp;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;

namespace Fermata.Audio.Tests;

internal static class SyntheticAudio
{
    public static IOptions<AudioOptions> Options { get; } = Microsoft.Extensions.Options.Options.Create(new AudioOptions
        { ModelsDirectory = Path.Combine(AppContext.BaseDirectory, "no-model-weights") });

    public static AudioSignal Signal(double duration, Func<double, double> sample, int rate = 22050)
    {
        var samples = Enumerable.Range(0, (int)Math.Round(duration * rate))
            .Select(i => (float)sample((double)i / rate)).ToArray();
        using var wav = Wave(samples, rate, 1, false);
        return WavReader.Read(wav);
    }

    public static MemoryStream Wave(float[] interleaved, int rate, short channels, bool ieee)
    {
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        short width = ieee ? (short)4 : (short)2;
        int bytes = interleaved.Length * width;
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write(ieee ? (short)3 : (short)1);
        writer.Write(channels);
        writer.Write(rate);
        writer.Write(rate * channels * width);
        writer.Write((short)(channels * width));
        writer.Write((short)(8 * width));
        writer.Write("data"u8);
        writer.Write(bytes);
        foreach (float sample in interleaved)
        {
            if (ieee) writer.Write(sample);
            else writer.Write((short)Math.Round(sample * 32768));
        }
        stream.Position = 0;
        return stream;
    }

    public static double Sine(double hz, double time) => Math.Sin(2 * Math.PI * hz * time);

    public static AlignmentResult Aligned(params (double Start, double Duration, int[] Pitches)[] events) =>
        new() { Notes = events.Select((e, i) => new AlignedNote { NoteId = $"n{i}", PerformedTimeSec = e.Start,
            DwellSec = e.Duration, PitchesMidi = e.Pitches, Measure = 1, BeatInBar = i, Matched = true }).ToArray() };

    public static VerifiedScore Score(params int[][] pitches) => new()
    {
        KeySignature = new(1, "major"),
        Notes = pitches.Select((p, i) => Note(i, 1, i, p)).ToArray()
    };

    public static VerifiedNote Note(int i, int measure, int beat, params int[] pitches) => new()
    {
        NoteId = $"n{i}", Measure = measure, BeatInBar = beat, PitchMidi = pitches, DurationBeats = 1
    };
}
