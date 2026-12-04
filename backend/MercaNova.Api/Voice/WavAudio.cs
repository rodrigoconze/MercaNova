using System.Buffers.Binary;

namespace MercaNova.Api.Voice;

internal static class WavAudio
{
    public const int MaxBytes = 2_000_000;
    public const int MaxRequestBytes = MaxBytes + 16_384;
    public const int MaxDurationMs = 60_000;
    private const int BytesPerSecond = 32_000;

    public static bool TryGetDuration(ReadOnlySpan<byte> audio, out int durationMs)
    {
        durationMs = 0;
        if (audio.Length < 12 || !audio[..4].SequenceEqual("RIFF"u8) ||
            ReadUInt32(audio[4..]) != audio.Length - 8 || !audio.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            return false;
        }

        var formatFound = false;
        var dataSize = 0;
        var remaining = audio[12..];
        while (!remaining.IsEmpty)
        {
            if (remaining.Length < 8)
            {
                return false;
            }

            var length = ReadUInt32(remaining[4..]);
            var paddedLength = (long)length + (length & 1);
            if (paddedLength > remaining.Length - 8)
            {
                return false;
            }

            var chunk = remaining.Slice(8, (int)length);
            if (remaining[..4].SequenceEqual("fmt "u8))
            {
                if (formatFound || chunk.Length < 16 || ReadUInt16(chunk) != 1 ||
                    ReadUInt16(chunk[2..]) != 1 || ReadUInt32(chunk[4..]) != 16_000 ||
                    ReadUInt32(chunk[8..]) != BytesPerSecond || ReadUInt16(chunk[12..]) != 2 ||
                    ReadUInt16(chunk[14..]) != 16)
                {
                    return false;
                }

                formatFound = true;
            }
            else if (remaining[..4].SequenceEqual("data"u8))
            {
                if (!formatFound || dataSize != 0 || length == 0 || (length & 1) != 0)
                {
                    return false;
                }

                dataSize = (int)length;
            }

            remaining = remaining[(8 + (int)paddedLength)..];
        }

        durationMs = (int)Math.Ceiling(dataSize * 1000d / BytesPerSecond);
        return formatFound && dataSize > 0;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt32LittleEndian(value);
    private static ushort ReadUInt16(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt16LittleEndian(value);
}
