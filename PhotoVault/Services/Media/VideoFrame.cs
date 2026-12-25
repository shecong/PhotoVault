using LibVLCSharp.Shared;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PhotoVault;

// Decode into a small RV32 buffer without opening a player window or accessing the audio device.
internal sealed class VideoFrame
{
    const int Edge = 384;
    static readonly Lazy<LibVLC> engine = new(() =>
    {
        RuntimeAssets.InitializeVideo();
        return new LibVLC("--quiet", "--no-audio", "--no-spu", "--no-interact", "--no-metadata-network-access",
            "--no-sub-autodetect-file", "--no-video-title-show", "--avi-index=2", "--avcodec-threads=1");
    });

    readonly TaskCompletionSource<bool> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly byte[] pixels = new byte[Edge * Edge * 4];
    IntPtr buffer;
    int width, height, stride, frames, savedWidth, savedHeight, savedStride;

    uint Format(ref IntPtr opaque, IntPtr chroma, ref uint w, ref uint h, ref uint pitch, ref uint lines)
    {
        if (w == 0 || h == 0) return 0;
        double scale = Math.Min(1d, (double)Edge / Math.Max(w, h));
        width = Math.Clamp((int)Math.Round(w * scale), 1, Edge);
        height = Math.Clamp((int)Math.Round(h * scale), 1, Edge);
        stride = (width * 4 + 31) & ~31;
        w = (uint)width; h = (uint)height;
        pitch = (uint)stride; lines = (uint)((height + 31) & ~31);
        Marshal.WriteInt32(chroma, 0x32335652); // RV32
        return 1;
    }

    IntPtr Lock(IntPtr opaque, IntPtr planes)
    {
        Marshal.WriteIntPtr(planes, buffer);
        return IntPtr.Zero;
    }

    void Unlock(IntPtr opaque, IntPtr picture, IntPtr planes)
    {
        if (done.Task.IsCompleted || width <= 0 || height <= 0) return;
        // Avoid the black lead-in of many clips, but keep a frame even for short dark videos.
        Marshal.Copy(buffer, pixels, 0, stride * height);
        savedWidth = width; savedHeight = height; savedStride = stride;
        frames++;
        int bright = 0;
        for (int y = 0; y < height; y += 8)
            for (int x = 0; x < width; x += 8)
            {
                int p = y * stride + x * 4;
                if (pixels[p] + pixels[p + 1] + pixels[p + 2] > 60) bright++;
            }
        if (frames >= 18 || bright > width * height / 1024) done.TrySetResult(true);
    }

    internal static Task<byte[]> Capture(Stream stream, CancellationTokenSource deadline) =>
        Task.Run(() => new VideoFrame().Decode(stream, deadline), deadline.Token);

    async Task<byte[]> Decode(Stream stream, CancellationTokenSource deadline)
    {
        var ct = deadline.Token;
        using var input = new PlaybackInput(stream);
        using var media = new Media(engine.Value, input);
        using var player = new MediaPlayer(engine.Value);
        player.EndReached += (_, _) => done.TrySetResult(false);
        player.EncounteredError += (_, _) => done.TrySetResult(false);
        var allocation = Marshal.AllocHGlobal(pixels.Length + 31);
        buffer = (allocation + 31) & ~(nint)31;
        try
        {
            player.SetVideoFormatCallbacks(Format, null);
            player.SetVideoCallbacks(Lock, Unlock, null);
            ct.ThrowIfCancellationRequested();
            if (!player.Play(media)) throw new InvalidDataException("无法解码视频。");
            try { await done.Task.WaitAsync(ct).ConfigureAwait(false); }
            finally
            {
                deadline.Cancel();
                player.Stop();
            }
            if (frames == 0) throw new InvalidDataException("未能获取视频画面。");
            Marshal.Copy(pixels, 0, buffer, savedStride * savedHeight);
            using var bitmap = new Bitmap(savedWidth, savedHeight, savedStride, PixelFormat.Format32bppRgb, buffer);
            using var jpeg = new MemoryStream();
            bitmap.Save(jpeg, ImageFormat.Jpeg);
            return jpeg.ToArray();
        }
        finally { Marshal.FreeHGlobal(allocation); }
    }
}
