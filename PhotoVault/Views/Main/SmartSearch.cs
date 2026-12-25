using System.Collections.Concurrent;

namespace PhotoVault;

sealed partial class MainWindow
{
    readonly Lazy<Recognition> recognition = new(() => new Recognition());
    readonly SemaphoreSlim inference = new(1);
    ConcurrentDictionary<Photo, Features> featureCache = new();
    readonly AntdUI.Checkbox semantic = new() { Text = "同时搜索画面", Bounds = new(25, 444, 156, 29), Checked = true };
    AntdUI.Button indexButton = null!;
    AntdUI.Label indexNote = null!;
    static string SearchHint => RuntimeAssets.ClipAvailable ? "搜索文件名、文字和画面" : "搜索文件名和图片文字";
    string indexPath = "";
    CancellationTokenSource? indexing, searching;
    bool paused;
    string Scope => source switch
    {
        AllDrives => $"all/{drives[2]?.IndexScope}/{drives[3]?.IndexScope}",
        0 => "local",
        1 => $"github/{user}/{library?.Name}/{library?.Branch}",
        _ => $"{source}/{drives[source]?.IndexScope}"
    };

    void SetupSearch(string directory)
    {
        indexPath = Path.Combine(directory, "search-v1.sqlite");
        indexButton = Ui.Btn(sidebar, "建立智能索引", "ThunderboltOutlined", 12, 401, 151, IndexAction);
        var more = indexMore = Ui.Btn(sidebar, "···", "", 164, 401, 39, () => ShowIndexMenu());
        more.IconSvg = null;
        more.AccessibleName = "暂停、继续或清除索引";
        sidebar.Controls.Add(semantic);
        semantic.CheckedChanged += (_, _) => Filter();
        indexNote = Ui.Label(sidebar, SearchHint, 24, 474, 187, 36, 9);
        indexNote.ForeColor = Ui.Muted;
        FormClosed += async (_, _) =>
        {
            indexing?.Cancel();
            searching?.Cancel();
            await inference.WaitAsync().ConfigureAwait(false);
            try { if (recognition.IsValueCreated) recognition.Value.Dispose(); }
            finally { inference.Release(); }
        };
    }

    void ShowIndexMenu()
    {
        var menu = new Ui.Popup();
        if (source is 2 or 3 && indexing == null)
            menu.Add("用缩略图补识别…", () => ConfirmIndex(false)).Enabled = indexButton.Enabled;
        else menu.Add(paused ? "继续识别" : "暂停识别", () =>
        {
            paused = !paused;
            SideText(indexButton, paused ? "继续识别" : "取消识别");
        }).Enabled = indexing != null;
        if (source is 2 or 3)
            menu.Add("用原图补识别当前结果…", () => ConfirmIndex(true)).Enabled =
                indexing == null && indexButton.Enabled && visible.Any(p => !p.IsVideo);
        menu.Add("清除所有本机智能索引", async () =>
        {
            if (indexing != null || !await EnsureCloudAccess() || Ui.Prompt(this, "清除所有图库的本机识别结果？照片文件会保留。", "清除智能索引",
                MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            searching?.Cancel();
            using var op = Work.Start("清除索引");
            indexButton.Enabled = false;
            try
            {
                var caches = drives.Select(d => d?.Cache).ToArray();
                await Task.Run(() =>
                {
                    foreach (var cache in caches) cache?.ClearPending();
                    if (File.Exists(indexPath)) { using var db = new SearchIndex(indexPath); db.Clear(); }
                });
                featureCache = new();
                if (!IsDisposed) { Filter(); indexNote.Text = "已清除智能索引"; }
            }
            catch { if (!IsDisposed) indexNote.Text = "清除失败，请重试"; }
            finally { if (!IsDisposed) indexButton.Enabled = true; }
        }).Enabled = indexing == null;
        
        menu.Show(indexButton, new Point(compactSidebar ? 0 : 100, indexButton.Height));
    }

    void IndexAction()
    {
        if (indexing != null)
        {
            if (paused) { paused = false; SideText(indexButton, "取消识别"); }
            else { indexing.Cancel(); SideText(indexButton, "正在停止…"); }
            return;
        }
        if (source == AllDrives)
        {
            var pause = Providers.Any(n => drives[n] != null && !autoIndex.IsPaused(n));
            foreach (int n in Providers)
                if (drives[n] != null && autoIndex.IsPaused(n) != pause) autoIndex.Toggle(n);
            ShowIndexMode();
            return;
        }
        if (source >= 2 && drives[source]?.Cache != null)
        {
            autoIndex.Toggle(source);
            ShowIndexMode();
            return;
        }
        ConfirmIndex(false);
    }

    void ConfirmIndex(bool originals)
    {
        if (busy || binBusy || source == AllDrives || restoring[source]) return;
        var items = (originals ? visible.Where(p => !p.IsVideo) : source == 0 ? catalogs[0].Where(gallery.LocalPredicate) : catalogs[source]).ToArray();
        if (items.Length == 0) { indexNote.Text = "没有可识别的项目"; return; }
        string detail = source == 0 ? "仅在本机处理。" :
            source >= 2 && !originals ? "仅使用网盘缩略图，缺失或失效会跳过。小字可能漏识别，可在「···」中选用原图补识别。" :
            $"将下载未做过原图识别的照片，包括仅识别过缩略图的照片。原图合计约 {items.Sum(x => (double)x.Size) / 1048576:N1} MB，可能产生网络流量。";
        if (Ui.Prompt(this, $"为{sources[source]}{(originals ? "当前筛选的" : "已加载的")} {items.Length:N0} 项建立索引？\n\n{detail}\n识别结果加密保存在本机，可随时取消，下次跳过已完成的照片。",
            "智能搜索", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK)
            _ = BuildIndex(items, originals);
    }

    internal async Task BuildIndex(Photo[] items, bool originals = false)
    {
        if (indexing != null) return;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(source == 0 ? lifetime.Token : cloudLife.Token);
        indexing = job;
        clearDrive.Enabled = false;
        var ct = job.Token;
        var scope = Scope;
        var drive = drives[source];
        var repo = library;
        var github = cloud;
        var n = source;
        bool thumbnails = n >= 2 && !originals;
        var cache = featureCache;
        var worker = new ManualIndexer(recognition, inference);
        using var task = Work.Start(sources[n] + "智能索引");
        var progress = new Progress<int>(count =>
        {
            if (indexing != job || IsDisposed || ct.IsCancellationRequested) return;
            task.Report($"{count:N0} / {items.Length:N0}");
            indexNote.Text = $"{(thumbnails ? "缩略图" : "已处理")} {count:N0} / {items.Length:N0}";
            if (search.Text.Trim().Length > 0 && searching == null && count % 5 == 1) SearchContent();
        });
        SideText(indexButton, "取消识别");
        indexNote.Text = "准备本机模型…";
        try
        {
            string summary = await worker.Run(indexPath, scope, n, drive, github, repo, items, thumbnails, cache,
                () => Volatile.Read(ref paused), progress, ct);
            if (!IsDisposed) indexNote.Text = summary;
        }
        catch (OperationCanceledException) { if (!IsDisposed) indexNote.Text = $"已保留 {worker.Retained} 项"; }
        catch (Exception ex)
        {
            if (!IsDisposed) indexNote.Text = ex is Microsoft.Data.Sqlite.SqliteException ? "索引不可用，请检查磁盘" : "识别中断，请检查原图或模型";
        }
        finally
        {
            indexing = null;
            paused = false;
            if (!IsDisposed)
            {
                clearDrive.Enabled = source != AllDrives && !restoring[source];
                SideText(indexButton, "建立智能索引");
                if (source >= 2 && drives[source]?.Cache != null) SideText(indexButton, autoIndex.Button(source));
                if (scope == Scope && search.Text.Trim().Length != 0) SearchContent();
            }
        }
    }

    async void SearchContent()
    {
        searching?.Cancel();
        string query = search.Text.Trim();
        if (!indexButton.Enabled || query == "" || catalogs[source].Count == 0 || !File.Exists(indexPath)) return;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(source == 0 ? lifetime.Token : cloudLife.Token);
        var ct = job.Token;
        searching = job;
        var scope = Scope;
        var cache = featureCache;
        var useClip = semantic.Checked;
        try
        {
            await Task.Delay(320, ct);
            using var task = Work.Start("智能搜索");
            int initial = catalogs[source].Count;
            var snapshot = catalogs[source].ToArray();
            var include = gallery.CaptureFilter();
            var scopes = source == AllDrives ? Providers.ToDictionary(n => n, n => $"{n}/{drives[n]?.IndexScope}") : null;
            var engine = new MediaSearch(recognition, inference);
            var matches = await Task.Run(() =>
            {
                var items = snapshot.Where(include).ToArray();
                return engine.Find(indexPath, scope, items, query, useClip, cache, ct, scopes);
            }, ct);
            if (ct.IsCancellationRequested || IsDisposed || Scope != scope) return;
            gallery.ApplyRanked(matches.All, initial);
            sub.Text = $"{visible.Count:N0} 项   ·   名称或文字 {visible.Count - matches.Similar}" + (useClip ? $"   ·   相关画面 {matches.Similar}" : "");

        }
        catch (OperationCanceledException) { }
        catch { if (!IsDisposed && !ct.IsCancellationRequested) indexNote.Text = "智能搜索失败，请检查索引或模型"; }
        finally { if (searching == job) searching = null; }
    }
}
