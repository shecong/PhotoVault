using System.Collections.Concurrent;

namespace PhotoVault;

sealed class DownloadViewModel(Photo[] items,
    Func<Photo, Stream, IProgress<long>, CancellationToken, Task> download)
{
    readonly ConcurrentQueue<string> failures = new();
    long written;
    int saved;
    public int Total => items.Length;
    public long Size { get; } = items.Sum(p => p.Size);
    public long Written => Interlocked.Read(ref written);
    public int Saved => Volatile.Read(ref saved);
    public int Failed => failures.Count;
    public string FailureSummary => string.Join(Environment.NewLine, failures.Take(8));

    sealed class Counter(DownloadViewModel vm) : IProgress<long>
    {
        long current;
        public void Report(long value)
        {
            Interlocked.Add(ref vm.written, value - current);
            current = value;
        }
    }

    public Task Run(string directory, CancellationToken ct) =>
        Parallel.ForEachAsync(items, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 2 },
            async (photo, token) =>
            {
                var counter = new Counter(this);
                try
                {
                    await OriginalFiles.SaveNew(directory, photo, (output, cancellation) =>
                        download(photo, output, counter, cancellation), token);
                    counter.Report(photo.Size);
                    Interlocked.Increment(ref saved);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    counter.Report(0);
                    var reason = ex switch
                    {
                        InvalidDataException => "文件不完整",
                        UnauthorizedAccessException => "无写入权限",
                        IOException => "读取或写入失败",
                        _ => "请检查网络和登录状态"
                    };
                    failures.Enqueue(photo.Name + " · " + reason);
                }
            });
}
