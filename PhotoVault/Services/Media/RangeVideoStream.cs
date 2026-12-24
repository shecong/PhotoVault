using System.Net;

namespace PhotoVault;

// LibVLC reads and seeks synchronously on its demux thread. Keep only the most recent 8 MiB.
sealed class RangeVideoStream : Stream
{
    internal const int BlockSize = 512 * 1024;
    readonly Func<long, long, CancellationToken, Task<HttpResponseMessage>> request;
    readonly CancellationTokenSource life;
    readonly LinkedList<(long Start, byte[] Bytes)> blocks = new();
    HttpResponseMessage? sequential;
    Stream? body;
    long length, offset;
    readonly Action<int>? received;

    RangeVideoStream(long size, Func<long, long, CancellationToken, Task<HttpResponseMessage>> request, CancellationToken ct, Action<int>? received)
    {
        this.received = received;
        length = size;
        this.request = request;
        life = CancellationTokenSource.CreateLinkedTokenSource(ct);
    }

    public static async Task<RangeVideoStream> Open(long size,
        Func<long, long, CancellationToken, Task<HttpResponseMessage>> request, CancellationToken ct, Action<int>? received = null)
    {
        var stream = new RangeVideoStream(size, request, ct, received);
        try { await stream.Load(0).ConfigureAwait(false); return stream; }
        catch { stream.Dispose(); throw; }
    }

    async Task Load(long start)
    {
        var ct = life.Token;
        ct.ThrowIfCancellationRequested();
        long end = start + BlockSize - 1;
        if (length > 0) end = Math.Min(end, length - 1);
        var res = await request(start, end, ct).ConfigureAwait(false);
        try
        {
            var headers = res.Content.Headers;
            if (headers.ContentType?.MediaType is "text/html" or "application/json") throw new InvalidDataException();
            if (res.StatusCode == HttpStatusCode.OK && start == 0 && blocks.Count == 0)
            {
                // The host ignored Range. Read from the open response as the decoder consumes it.
                length = headers.ContentLength ?? length;
                body = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                sequential = res;
                return;
            }
            var range = headers.ContentRange;
            if (res.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
                range.From != start || range.To == null || range.To > end || range.Length is not > 0 ||
                (length > 0 && range.Length != length) || range.To != Math.Min(end, range.Length.Value - 1))
                throw new InvalidDataException("网盘返回的视频分段与请求不匹配，请刷新。");
            length = range.Length.Value;
            var bytes = new byte[checked((int)(range.To.Value - start + 1))];
            using var input = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            for (int filled = 0; filled < bytes.Length;)
            {
                int read = await input.ReadAsync(bytes.AsMemory(filled), ct).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                received?.Invoke(read);
                filled += read;
            }
            blocks.AddFirst((start, bytes));
            if (blocks.Count > 16) blocks.RemoveLast();
        }
        finally { if (sequential != res) res.Dispose(); }
    }

    public override int Read(byte[] buffer, int index, int count)
    {
        ValidateBufferArguments(buffer, index, count);
        life.Token.ThrowIfCancellationRequested();
        if (count == 0 || (length > 0 && offset >= length)) return 0;
        if (body != null)
        {
            int got = body.ReadAsync(buffer.AsMemory(index, count), life.Token).AsTask().GetAwaiter().GetResult();
            received?.Invoke(got);
            offset += got;
            return got;
        }
        long start = offset / BlockSize * BlockSize;
        var node = blocks.First;
        while (node != null && node.Value.Start != start) node = node.Next;
        if (node == null) Load(start).GetAwaiter().GetResult();
        else { blocks.Remove(node); blocks.AddFirst(node); }
        var bytes = blocks.First!.Value.Bytes;
        int position = (int)(offset - start);
        int amount = Math.Min(bytes.Length - position, count);
        Buffer.BlockCopy(bytes, position, buffer, index, amount);
        offset += amount;
        return amount;
    }

    public override long Seek(long delta, SeekOrigin origin)
    {
        if (!CanSeek) throw new NotSupportedException();
        long next = checked(delta + (origin switch
        {
            SeekOrigin.Begin => 0L, SeekOrigin.Current => offset, SeekOrigin.End => length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        }));
        if (next < 0 || next > length) throw new IOException("超出视频长度");
        return offset = next;
    }

    public override bool CanRead => !life.IsCancellationRequested;
    public override bool CanSeek => CanRead && body == null;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => offset; set => Seek(value, SeekOrigin.Begin); }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int index, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            life.Cancel();
            body?.Dispose();
            sequential?.Dispose();
            blocks.Clear(); life.Dispose();
        }
        base.Dispose(disposing);
    }
    bool disposed;
}
