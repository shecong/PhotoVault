namespace PhotoVault;

sealed partial class MainWindow
{
    void AddZoomControls(int right)
    {
        var smaller = Ui.Btn(content, "", "MinusOutlined", right - 92, 68, 42, () => wall.StepZoom(-1));
        var bigger = Ui.Btn(content, "", "PlusOutlined", right - 44, 68, 42, () => wall.StepZoom(1));
        smaller.Anchor = bigger.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        smaller.AccessibleName = "缩小照片墙";
        bigger.AccessibleName = "放大照片墙";
        var group = new AntdUI.Panel { Radius = 8, Bounds = new(right - 301, 72, 198, 32), Back = Color.FromArgb(242, 244, 247), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        content.Controls.Add(group);
        int[] sizes = [Wall.Small, Wall.Medium, Wall.Large];
        string[] titles = ["小图", "中图", "大图"];
        var buttons = new AntdUI.Button[3];
        for (int i = 0; i < sizes.Length; i++)
        {
            int target = sizes[i];
            var button = Ui.Btn(group, titles[i], "", 66 * i, 0, 66, () => wall.SetSize(target));
            button.IconSvg = null;
            button.Height = 32;
            button.Radius = 7;
            button.Font = Ui.Font(9);
            buttons[i] = button;
        }
        wall.LayoutChanged += () =>
        {
            group.Back = Ui.Pill;
            smaller.Enabled = wall.CanShrink;
            bigger.Enabled = wall.CanEnlarge;
            for (int i = 0; i < buttons.Length; i++)
            {
                bool selected = wall.Columns == wall.ColumnsFor(sizes[i]);
                buttons[i].DefaultBack = selected ? Ui.Active : Ui.Pill;
                buttons[i].ForeColor = selected ? Ui.Blue : Ui.Ink;
            }
        };
    }
}
