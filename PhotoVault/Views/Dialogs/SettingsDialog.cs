namespace PhotoVault;

sealed class SettingsDialog : AppWindow
{
    internal bool LockNow { get; private set; }

    public SettingsDialog(MainWindow main, bool lockAfter)
    {
        Text = "设置"; Font = Ui.Font(); StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        SetContentSize(608, 588);
        var settings = main.Options;
        var security = main.Security;
        var enabled = security.Enabled;
        Ui.Label(this, "通用设置", 26, 14, 250, 43, 15, true);
        Ui.Label(this, "默认缩略图", 26, 67, 112, 36);
        var sizes = new AntdUI.Select { Bounds = new(135, 63, 135, 44), List = true, WheelModifyEnabled = false };
        sizes.Items.Add("小图"); sizes.Items.Add("中图"); sizes.Items.Add("大图");
        int[] values = [Wall.Small, Wall.Medium, Wall.Large];
        sizes.SelectedIndex = Array.IndexOf(values, settings.Tile);
        Ui.Label(this, "回收站保留天数", 316, 67, 149, 36);
        var days = new AntdUI.InputNumber { Bounds = new(466, 63, 115, 44), Minimum = 1, Maximum = 365,
            AlwaysShowControl = true, WheelModifyEnabled = false, Value = main.recycle.Days };
        var semantic = new AntdUI.Checkbox { Text = RuntimeAssets.ClipAvailable ? "搜索时同时匹配画面" : "未加载画面模型", Bounds = new(22, 115, 270, 34), Enabled = RuntimeAssets.ClipAvailable, Checked = RuntimeAssets.ClipAvailable && settings.Semantic };
        var restore = new AntdUI.Checkbox { Text = "启动时打开缓存照片墙", Bounds = new(310, 115, 275, 34), Checked = settings.RestoreWall };
        var recursive = new AntdUI.Checkbox { Text = "网盘扫描默认包含子文件夹", Bounds = new(22, 158, 300, 34), Checked = settings.Recursive };
        Controls.AddRange([sizes, days, semantic, restore, recursive]);
        var result = Ui.Label(this, "", 26, 199, 555, 34, 9);
        result.ForeColor = Ui.Muted;
        bool working = false;
        Ui.Btn(this, "保存通用设置", "", 415, 158, 167, async () =>
        {
            if (working) return;
            try
            {
                working = true;
                using var task = Work.Start("保存设置");
                await main.ApplySettings(settings with { Tile = values[sizes.SelectedIndex], Semantic = semantic.Enabled ? semantic.Checked : settings.Semantic, RestoreWall = restore.Checked, Recursive = recursive.Checked }, (int)days.Value);
                result.Text = "设置已保存。新的保留天数仅对之后移入的项目生效。";
            }
            catch { result.Text = "保存失败，请检查本地写入权限。"; }
            finally { working = false; }
        }, true);

        Ui.Label(this, enabled ? "云端锁  ·  已启用" : "云端锁  ·  未启用", 26, 246, 500, 41, 15, true);
        Ui.Label(this, "仅锁定 GitHub 图库、在线网盘和网盘回收站。本地照片始终可用。",
            26, 290, 561, 40, 9).ForeColor = Ui.Muted;
        var current = UnlockDialog.Password("当前密码", 21, 339, 178);
        current.Visible = enabled;
        var pin = UnlockDialog.Password("新密码（4 位数字）", enabled ? 202 : 21, 339, enabled ? 190 : 279);
        var repeat = UnlockDialog.Password("再次输入新密码", enabled ? 394 : 302, 339, enabled ? 188 : 280);
        var hint = new AntdUI.Input { Bounds = new(21, 393, 561, 44), MaxLength = 24, PlaceholderText = "密码提示（可选，锁屏时可见，请勿填写密码）" };
        if (enabled) hint.Text = security.Hint;
        Controls.AddRange([current, pin, repeat, hint]);
        var note = Ui.Label(this, "请记住密码，软件不提供找回功能。", 26, 444, 555, 48, 9);
        note.ForeColor = Ui.Muted;
        var disable = Ui.Btn(this, "关闭云端锁", "", 21, 516, 156, () => Change(true));
        disable.Visible = enabled;
        disable.ForeColor = Ui.Danger;
        Ui.Btn(this, "关闭", "", 271, 516, 110, Close);
        Ui.Btn(this, enabled ? "修改密码" : "启用并锁定", "LockOutlined", 385, 516, 197, () => Change(false), true);
        FormClosing += (_, e) => { if (working) e.Cancel = true; };
        if (lockAfter) Shown += (_, _) => pin.Focus();

        async void Change(bool remove)
        {
            if (working) return;
            var old = current.Text ?? "";
            var next = pin.Text ?? "";
            var again = repeat.Text ?? "";
            var reminder = hint.Text ?? "";
            working = true;
            try
            {
                using var task = Work.Start("更新云端锁");
                await Task.Run(() =>
                {
                    if (remove) security.Disable(old);
                    else security.Configure(old, next, again, reminder);
                });
                LockNow = lockAfter && !remove;
                working = false;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                note.ForeColor = Ui.Danger;
                note.Text = ex is InvalidOperationException ? ex.Message : "无法保存云端锁，请检查本地存储。";
            }
            finally { working = false; }
        }
    }
}
