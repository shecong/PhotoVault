namespace PhotoVault;

sealed partial class MainWindow
{
    readonly IndexViewModel autoIndex;
    internal int AutomaticWrites => Volatile.Read(ref autoIndex.AutomaticWrites);

    void ShowIndexMode()
    {
        if (indexing != null) return;
        if (source == AllDrives)
        {
            SideText(indexButton, Providers.Any(n => drives[n] != null && !autoIndex.IsPaused(n)) ? "暂停自动识别" : "继续自动识别");
            indexNote.Text = "搜索百度和夸克的内容";
            return;
        }
        bool enabled = source >= 2 && drives[source]?.Cache != null;
        SideText(indexButton, enabled ? autoIndex.Button(source) : "建立智能索引");
        indexNote.Text = enabled ? autoIndex.Note(source) : SearchHint;
    }

    readonly WorkBoard.Job?[] automaticJobs = new WorkBoard.Job?[4];

    void IndexUpdated(int n, bool refresh)
    {
        if (IsDisposed) return;
        if (autoIndex.Active[n] && !autoIndex.IsPaused(n))
            (automaticJobs[n] ??= Work.Start(sources[n])).Report(autoIndex.Note(n));
        else { automaticJobs[n]?.Dispose(); automaticJobs[n] = null; }
        if (!Showing(n) || indexing != null) return;
        ShowIndexMode();
        if (refresh && search.Text.Trim().Length > 0 && searching == null) SearchContent();
    }
}
