using LibVLCSharp.Shared;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace PhotoVault;

enum ProbeResult { Unknown, Readable, Unreadable }

// Results belong to the exact imported item. Refreshing it creates a fresh item.
sealed class LocalMediaProbe : IDisposable
{
    static readonly ConditionalWeakTable<Photo, Status> results = new();
    sealed class Status { public volatile ProbeResult Value; }
    internal static ProbeResult Get(Photo file) => results.TryGetValue(file, out var state) ? state.Value : ProbeResult.Unknown;
    internal static void Mark(Photo file, ProbeResult value) => results.GetOrCreateValue(file).Value = value;
    LibVLC? engine;

    internal ProbeResult Check(Photo file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (file.Blob != null || file.Origin != 0) return ProbeResult.Unknown;
        try
        {
            var info = new FileInfo(file.Path);
            bool Stable() => info.Exists && info.Length == file.Size && info.LastWriteTime == file.Date &&
                (info.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint)) == 0;
            if (!Stable()) return ProbeResult.Unknown;
            using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var result = stream.Length == 0 ? ProbeResult.Unreadable :
                file.IsVideo ? Video(stream, ct) : Image(stream);
            ct.ThrowIfCancellationRequested();
            info.Refresh();
            return Stable() ? result : ProbeResult.Unknown;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return ProbeResult.Unknown; }
    }

    static ProbeResult Image(Stream stream)
    {
        if (stream.Length > 100 * 1024 * 1024) return ProbeResult.Unreadable;
        try
        {
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            if ((long)frame.PixelWidth * frame.PixelHeight > 120_000_000) return ProbeResult.Unreadable;
            int stride = (frame.Format.BitsPerPixel * frame.PixelWidth + 7) / 8;
            if (stride <= 0 || stride > 4_194_304) return ProbeResult.Unknown;
            // Read through the last scanline, without keeping a full-size output bitmap.
            frame.CopyPixels(new System.Windows.Int32Rect(0, frame.PixelHeight - 1, frame.PixelWidth, 1), new byte[stride], stride, 0);
            return ProbeResult.Readable;
        }
        catch (Exception e) when (e is FileFormatException or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // The wall supports a GDI+ fallback for unusual metadata and formats.
            stream.Position = 0;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            try { using var thumb = Images.Thumbnail(bytes); return ProbeResult.Readable; }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or System.Runtime.InteropServices.ExternalException)
            { return ProbeResult.Unreadable; }
        }
    }

    ProbeResult Video(Stream stream, CancellationToken ct)
    {
        if (engine == null)
        {
            RuntimeAssets.InitializeVideo();
            engine = new LibVLC("--quiet", "--no-audio", "--vout=dummy", "--no-interact",
                "--no-metadata-network-access", "--no-sub-autodetect-file", "--avi-index=2", "--avcodec-threads=1");
        }
        using var input = new PlaybackInput(stream);
        using var media = new Media(engine, input);
        using var player = new MediaPlayer(engine);
        if (!player.Play(media)) return ProbeResult.Unknown;
        try
        {
            long end = Environment.TickCount64 + 4500;
            while (Environment.TickCount64 < end)
            {
                ct.ThrowIfCancellationRequested();
                if (input.Failed) return ProbeResult.Unknown;
                var state = player.State;
                if (media.Statistics.DecodedVideo > 0) return ProbeResult.Readable;
                if (state is VLCState.Ended or VLCState.Error)
                    return input.Failed ? ProbeResult.Unknown : ProbeResult.Unreadable;
                ct.WaitHandle.WaitOne(25);
            }
            return ProbeResult.Unknown;
        }
        finally { player.Stop(); }
    }

    public void Dispose() => engine?.Dispose();
}
