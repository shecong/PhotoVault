using System.ComponentModel;

namespace PhotoVault;

sealed class VideoViewModel(Photo item, Func<Stream, IProgress<long>, CancellationToken, Task> download) : INotifyPropertyChanged, IProgress<long>
{
    public event PropertyChangedEventHandler? PropertyChanged;
    readonly CancellationTokenSource life = new();
    string? temp;
    public string Status { get; private set; } = "正在准备视频…";
    public bool Ready { get; private set; }
    public string FilePath => temp ?? item.Path;

    long received, previous;
    long sampleTime = Environment.TickCount64;
    public string Speed { get; private set; } = "0 KB/s";
    public void AddReceived(int bytes) => Interlocked.Add(ref received, bytes);
    void IProgress<long>.Report(long total) => Interlocked.Exchange(ref received, total);

    public void SampleSpeed()
    {
        long now = Environment.TickCount64;
        long elapsed = now - sampleTime;
        if (elapsed < 1000) return;
        long total = Interlocked.Read(ref received);
        double rate = (total - previous) * 1000d / elapsed / 1024;
        Speed = rate >= 1024 ? $"{rate / 1024:N2} MB/s" : $"{rate:N0} KB/s";
        sampleTime = now;
        previous = total;
        if (!Ready && temp != null) Report(total);
    }

    void Report(long bytes)
    {
        if (life.IsCancellationRequested || Ready) return;
        Status = $"正在缓冲 {bytes / 1048576d:N1} / {item.Size / 1048576d:N1} MiB，关闭窗口可取消";
        PropertyChanged?.Invoke(this, new(nameof(Status)));
    }

    public async Task<Uri> Prepare()
    {
        if (item.Blob != null)
        {
            var file = Path.Combine(Path.GetTempPath(), "PhotoVault-" + Guid.NewGuid().ToString("N") + Path.GetExtension(item.Name));
            Report(0);
            try
            {
                await using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
                {
                    temp = file;
                    await Task.Run(() => download(output, this, life.Token), life.Token);
                }
                life.Token.ThrowIfCancellationRequested();
            }
            catch { await Cleanup(); throw; }
        }
        Ready = true;
        return new Uri(FilePath);
    }

    public async Task Save(string destination, bool streaming)
    {
        if (!streaming) { await Task.Run(() => File.Copy(FilePath, destination, true)); return; }
        await OriginalFiles.SaveAs(destination, item, (output, ct) => download(output, new Progress<long>(), ct), life.Token);
    }

    public CancellationToken Token => life.Token;
    public void Cancel() => life.Cancel();

    public async Task Cleanup()
    {
        life.Cancel();
        if (temp is not string file) return;
        for (int i = 0; i < 5; i++)
        {
            try { File.Delete(file); temp = null; return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { await Task.Delay(200).ConfigureAwait(false); }
        }
    }
}
