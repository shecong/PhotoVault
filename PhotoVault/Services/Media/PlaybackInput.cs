using LibVLCSharp.Shared;
using System.Runtime.InteropServices;

namespace PhotoVault;

// Keep native callbacks exception-safe. The owner cancels network reads before stopping the player.
sealed class PlaybackInput : MediaInput
{
    readonly Stream stream;
    readonly byte[] buffer = new byte[128 * 1024];
    public bool Failed { get; private set; }

    public PlaybackInput(Stream stream)
    {
        this.stream = stream;
        CanSeek = stream.CanSeek;
    }

    public override bool Open(out ulong size)
    {
        size = ulong.MaxValue;
        try
        {
            if (CanSeek) stream.Position = 0;
            if (stream.Length > 0) size = (ulong)stream.Length;
            return stream.CanRead;
        }
        catch { return false; }
    }

    public override int Read(IntPtr ptr, uint length)
    {
        try
        {
            int read = stream.Read(buffer, 0, (int)Math.Min((uint)buffer.Length, length));
            if (read > 0) Marshal.Copy(buffer, 0, ptr, read);
            return read;
        }
        catch { Failed = true; return -1; }
    }

    public override bool Seek(ulong offset)
    {
        try { return CanSeek && stream.Seek(checked((long)offset), SeekOrigin.Begin) == (long)offset; }
        catch { return false; }
    }
    public override void Close() { }
}
