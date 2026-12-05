using System.Buffers.Binary;
using Fermata.Core.Abstractions;

namespace Fermata.Agent.Tools;

internal sealed record EnvelopeSample(double TimeSec, double Dbfs);

internal static class WaveEnvelope
{
    private sealed record Format(int Rate, int Channels);

    internal static async Task<IReadOnlyList<EnvelopeSample>> ReadAsync(IObjectStorage storage, string key,
        double start, double end, double interval, CancellationToken ct)
    {
        await using var stream = await storage.OpenReadAsync(key, ct);
        var (format, bytes) = await ReadHeaderAsync(stream, ct);
        var stride = format.Channels * sizeof(short);
        var frames = bytes / stride;
        var from = (long)Math.Min(frames, start * format.Rate);
        var to = (long)Math.Min(frames, end * format.Rate);
        await SkipAsync(stream, from * stride, ct);
        var hop = Math.Max(1, (int)(format.Rate * interval));
        var buffer = new byte[hop * stride];
        var result = new List<EnvelopeSample>();
        for (var index = from; index < to; index += hop)
        {
            var length = (int)Math.Min(to - index, hop) * stride;
            await stream.ReadExactlyAsync(buffer.AsMemory(0, length), ct);
            result.Add(new((double)index / format.Rate, Dbfs(buffer.AsSpan(0, length))));
        }
        return result;
    }

    private static async Task<(Format Format, uint DataBytes)> ReadHeaderAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[12];
        await stream.ReadExactlyAsync(header, ct);
        if (!header.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !header.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Expected a RIFF WAV file.");
        Format? format = null;
        while (true)
        {
            await stream.ReadExactlyAsync(header.AsMemory(0, 8), ct);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            if (header.AsSpan(0, 4).SequenceEqual("data"u8))
                return (format ?? throw new InvalidDataException("Missing WAV format chunk."), size);
            var isFormat = header.AsSpan(0, 4).SequenceEqual("fmt "u8);
            if (isFormat)
                format = await ReadFormatAsync(stream, size, ct);
            await SkipAsync(stream, size + (long)(size % 2) - (isFormat ? 16 : 0), ct);
        }
    }

    private static async Task<Format> ReadFormatAsync(Stream stream, uint size, CancellationToken ct)
    {
        if (size < 16)
            throw new InvalidDataException("Truncated WAV format.");
        var fmt = new byte[16];
        await stream.ReadExactlyAsync(fmt, ct);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(2));
        var rate = BinaryPrimitives.ReadInt32LittleEndian(fmt.AsSpan(4));
        if (BinaryPrimitives.ReadUInt16LittleEndian(fmt) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(14)) != 16 || channels is < 1 or > 32 || rate is < 1 or > 384_000)
            throw new InvalidDataException("Expected 16-bit PCM WAV.");
        return new(rate, channels);
    }

    private static async Task SkipAsync(Stream stream, long count, CancellationToken ct)
    {
        if (stream.CanSeek)
        {
            stream.Seek(count, SeekOrigin.Current);
            return;
        }
        var buffer = new byte[8192];
        while (count > 0)
        {
            var length = (int)Math.Min(count, buffer.Length);
            await stream.ReadExactlyAsync(buffer.AsMemory(0, length), ct);
            count -= length;
        }
    }

    private static double Dbfs(ReadOnlySpan<byte> bytes)
    {
        var energy = 0d;
        for (var offset = 0; offset < bytes.Length; offset += 2)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(bytes[offset..]) / 32768d;
            energy += sample * sample;
        }
        return Math.Round(10 * Math.Log10(Math.Max(1e-12, energy / (bytes.Length / 2))), 1);
    }
}
