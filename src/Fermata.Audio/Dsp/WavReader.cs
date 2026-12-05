using System.Buffers.Binary;
using System.Text;

namespace Fermata.Audio.Dsp;

public sealed record AudioSignal(float[] Samples, int SampleRate)
{
    public double DurationSec => (double)Samples.Length / SampleRate;

    public AudioSignal Slice(double start, double end)
    {
        int first = (int)Math.Round(Math.Clamp(start, 0, DurationSec) * SampleRate);
        int last = (int)Math.Round(Math.Clamp(end, 0, DurationSec) * SampleRate);
        return new(Samples[first..Math.Max(first, last)], SampleRate);
    }

    public AudioSignal Resample(int rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
        if (rate == SampleRate) return this;
        var result = new float[(int)Math.Round(DurationSec * rate)];
        for (int i = 0; i < result.Length; i++)
        {
            double position = Math.Min((double)i * SampleRate / rate, Samples.Length - 1);
            int left = (int)position;
            result[i] = (float)(Samples[left] + (Samples[Math.Min(left + 1, Samples.Length - 1)] - Samples[left]) * (position - left));
        }
        return new(result, rate);
    }

    internal AudioSignal TrimTrailingSilence(double rms, CancellationToken ct)
    {
        int block = Math.Max(1, SampleRate / 50);
        for (int end = Samples.Length; end > 0; end -= block)
        {
            ct.ThrowIfCancellationRequested();
            int start = Math.Max(0, end - block);
            if (Power(Samples.AsSpan(start, end - start)) >= rms * rms)
                return end == Samples.Length ? this : new(Samples[..end], SampleRate);
        }
        return new([], SampleRate);
    }

    private static double Power(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float sample in samples) sum += sample * sample;
        return sum / samples.Length;
    }
}

public static class WavReader
{
    private sealed record Format(int Encoding, int Channels, int Rate, int Bits, int BlockAlign);

    public static async Task<AudioSignal> ReadAsync(string path, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        using var stream = new MemoryStream(bytes, writable: false);
        return Read(stream, ct);
    }

    public static AudioSignal Read(Stream stream, CancellationToken ct = default)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        if (Tag(reader) != "RIFF") throw new InvalidDataException("Expected RIFF.");
        long remaining = reader.ReadUInt32() - 4L;
        if (remaining < 0 || Tag(reader) != "WAVE") throw new InvalidDataException("Expected WAVE.");
        Format? format = null;
        byte[]? data = null;
        while (remaining >= 8 && (format is null || data is null))
        {
            ct.ThrowIfCancellationRequested();
            string tag = Tag(reader);
            uint size = reader.ReadUInt32();
            long padded = size + (size & 1L);
            if (padded > remaining - 8 || size > Array.MaxLength)
                throw new InvalidDataException("Invalid WAV chunk size.");
            var chunk = reader.ReadBytes((int)size);
            if (chunk.Length != size) throw new EndOfStreamException();
            if (tag == "fmt ") format = ReadFormat(chunk);
            if (tag == "data") data = chunk;
            if ((size & 1) != 0) reader.ReadByte();
            remaining -= 8 + padded;
        }
        return Decode(data ?? throw new InvalidDataException("Missing WAV data."),
            format ?? throw new InvalidDataException("Missing WAV format."), ct);
    }

    private static string Tag(BinaryReader reader) => Encoding.ASCII.GetString(reader.ReadBytes(4));

    private static Format ReadFormat(byte[] chunk)
    {
        if (chunk.Length < 16) throw new InvalidDataException("Incomplete WAV format.");
        var format = new Format(BinaryPrimitives.ReadUInt16LittleEndian(chunk),
            BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(2)), BinaryPrimitives.ReadInt32LittleEndian(chunk.AsSpan(4)),
            BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(14)), BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(12)));
        if ((format.Encoding, format.Bits) is not ((1, 16) or (3, 32)))
            throw new NotSupportedException("Only PCM16 and IEEE float32 WAV are supported.");
        if (format.Rate <= 0 || format.Channels == 0 || format.BlockAlign != format.Channels * (format.Bits / 8))
            throw new InvalidDataException("Invalid WAV format values.");
        return format;
    }

    private static AudioSignal Decode(byte[] data, Format format, CancellationToken ct)
    {
        if (data.Length % format.BlockAlign != 0) throw new InvalidDataException("Incomplete WAV sample frame.");
        float[] samples = new float[data.Length / format.BlockAlign];
        for (int i = 0; i < samples.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            samples[i] = Mix(data.AsSpan(i * format.BlockAlign, format.BlockAlign), format.Bits / 8, format.Channels);
        }
        return new(samples, format.Rate);
    }

    private static float Mix(ReadOnlySpan<byte> frame, int width, int channels)
    {
        double sum = 0;
        for (int i = 0; i < frame.Length; i += width)
        {
            float value = width == 2 ? BinaryPrimitives.ReadInt16LittleEndian(frame[i..]) / 32768f
                : BinaryPrimitives.ReadSingleLittleEndian(frame[i..]);
            sum += float.IsFinite(value) ? value : 0;
        }
        return (float)(sum / channels);
    }
}
