using static System.Buffers.Binary.BinaryPrimitives;

namespace PhotoVault;

static class LocalMedia
{
    // Called only by import and scan workers. Unknown dimensions stay visible.
    public static Photo Inspect(FileInfo file)
    {
        var item = new Photo(file.FullName, file.Length, file.LastWriteTime);
        if (item.IsVideo || file.Length < 26 || file.Attributes.HasFlag(FileAttributes.Offline)) return item;
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[26];
            stream.ReadExactly(header);
            var (width, height) = Dimensions(header, stream);
            if (width > 0 && height > 0) return item with { LongEdge = Math.Max(width, height) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return item;
    }

    static (int, int) Dimensions(ReadOnlySpan<byte> h, Stream input)
    {
        if (h[0] == 137 && h[1..4].SequenceEqual("PNG"u8) && h[12..16].SequenceEqual("IHDR"u8))
            return (ReadInt32BigEndian(h[16..]), ReadInt32BigEndian(h[20..]));
        if (h[..3].SequenceEqual("GIF"u8))
            return (ReadUInt16LittleEndian(h[6..]), ReadUInt16LittleEndian(h[8..]));
        if (h[..2].SequenceEqual("BM"u8))
        {
            if (ReadInt32LittleEndian(h[14..]) == 12)
                return (ReadUInt16LittleEndian(h[18..]), ReadUInt16LittleEndian(h[20..]));
            int height = ReadInt32LittleEndian(h[22..]);
            return (ReadInt32LittleEndian(h[18..]), height == int.MinValue ? 0 : Math.Abs(height));
        }
        if (h[0] != 255 || h[1] != 216) return default;
        input.Position = 2;
        Span<byte> segment = stackalloc byte[5];
        for (int i = 0; i < 128 && input.Position < 2_097_152; i++)
        {
            if (input.ReadByte() != 255) break;
            int marker = input.ReadByte();
            if (marker == 255) { input.Position--; continue; }
            if (marker is -1 or 0xDA or 0xD9) break;
            input.ReadExactly(segment[..2]);
            int length = ReadUInt16BigEndian(segment);
            if (length < 2) break;
            if (length >= 7 && marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                input.ReadExactly(segment);
                return (ReadUInt16BigEndian(segment[3..]), ReadUInt16BigEndian(segment[1..]));
            }
            input.Position += length - 2;
        }
        return default;
    }
}
