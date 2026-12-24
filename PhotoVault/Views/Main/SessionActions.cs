using Pandre.Core;
namespace PhotoVault;

sealed partial class MainWindow
{
    readonly DriveSessions sessions;
    static PanProvider ProviderFor(int index) => index switch
    {
        2 => PanProvider.Baidu,
        3 => PanProvider.Quark,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    internal bool IsConnected(int index) => drives[index] != null;

    async Task RestoreDrives(CancellationToken ct)
    {
        foreach (int index in new[] { 2, 3 })
        {
            try
            {
                var login = await Task.Run(() => sessions.Load(ProviderFor(index)));
                if (IsDisposed || ct.IsCancellationRequested) return;
                if (login == null)
                {
                    if (File.Exists(Marker(index))) { SetExpired(index, true); notes[index] = "登录已过期，请重新扫码。"; }
                    continue;
                }
                drives[index] = new PanDrive(login);
                SetupDriveCache(index, drives[index]!);
                notes[index] = "已恢复本机登录，请选择扫描目录。";
            }
            catch (Exception)
            {
                if (ct.IsCancellationRequested) return;
                notes[index] = "无法恢复本机登录，请重新扫码。";
            }
        }
    }

    internal async Task AcceptLogin(PanCredential login)
    {
        var ct = cloudLife.Token;
        if (CloudLocked) return;
        if (login.Provider != ProviderFor(source)) throw new ArgumentException("网盘类型不匹配");
        try { AttachDrive(new PanDrive(login)); SetExpired(source, false); }
        catch (Exception) { status.Text = "无法建立会话，请重新扫码。"; return; }
        try
        {
            using var task = Work.Start("保存" + sources[source] + "登录");
            managingSession = true;
            await Task.Run(() => sessions.Save(login));
            if (IsDisposed || ct.IsCancellationRequested) return;
            SetupDriveCache(source, drives[source]!);
            notes[source] = "已加密保存登录状态，请选择扫描目录。";
        }
        catch (Exception)
        {
            if (ct.IsCancellationRequested) return;
            notes[source] = "本地保存失败，本次仍可使用。重启后需要重新扫码。";
        }
        finally { managingSession = false; }
        status.Text = notes[source];
    }

    internal async Task DisconnectDrive()
    {
        var ct = cloudLife.Token;
        if (CloudLocked || busy) return;
        var n = source;
        var cache = drives[n]?.Cache;
        if (binBusy) { status.Text = "回收站处理中，请稍后再试"; return; }
        using var task = Work.Start("断开" + sources[source]);
        managingSession = true;
        try
        {
            var store = recycle.Store(source);
            if (await Task.Run(() => store.Read().Count) > 0 && !ct.IsCancellationRequested && Ui.Prompt(this,
                "断开将取消该网盘尚未执行的预约删除，并清除本次登录的回收站记录。继续吗？",
                "断开网盘", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            if (IsDisposed || ct.IsCancellationRequested) return;
            StopWarm(source);
            await Task.Run(async () =>
            {
                store.Disconnect();
                await sessions.Forget(ProviderFor(n));
                try { cache?.Clear(); } catch { }
            });
        }
        catch (Exception)
        {
            if (ct.IsCancellationRequested) return;
            notes[source] = status.Text = "无法清除本地登录，请检查文件权限后重试断开。";
            return;
        }
        finally { managingSession = false; }
        if (IsDisposed || ct.IsCancellationRequested) return;
        SetExpired(source, false);
        AttachDrive(null);
    }

    internal async Task ExpireDrive(int index)
    {
        if (CloudLocked) return;
        var ct = cloudLife.Token;
        var cache = drives[index]?.Cache;
        SetExpired(index, true);
        using var task = Work.Start("清理" + sources[index] + "过期登录");
        restoring[index] = true;
        try
        {
            var store = recycle.Store(index);
            StopWarm(index);
            autoIndex.StopAuto(index);
            await Task.Run(async () =>
            {
                await sessions.Forget(ProviderFor(index));
                try { store.Disconnect(); } catch { }
                try { cache?.Clear(); } catch { }
            });
        }
        catch (Exception)
        {
            if (ct.IsCancellationRequested) return;
            notes[index] = "登录已失效，本地清除失败，请重试断开连接。";
            if (source == index) status.Text = notes[index];
            return;
        }
        finally { if (!ct.IsCancellationRequested) restoring[index] = false; }
        if (IsDisposed || ct.IsCancellationRequested) return;
        var old = drives[index];
        drives[index] = null;
        autoIndex.StopAuto(index);
        StopWarm(index);

        ranges[index].Clear();
        catalogs[index] = [];
        notes[index] = "登录已过期，请重新扫码。";
        if (source == index) Switch(index);
        else if (source == AllDrives) { EndSelection(); Filter(); }
        if (old != null) { wall.ClearCache(); wall.Invalidate(); old.Dispose(); }
    }
}
