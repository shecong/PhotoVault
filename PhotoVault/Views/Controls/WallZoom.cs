namespace PhotoVault;

sealed partial class Wall : IMessageFilter
{
    internal const int Small = 98, Medium = 170, Large = 286;
    internal int Columns => cols;
    internal int GridWidth => Math.Max(1, Width - SystemInformation.VerticalScrollBarWidth);
    int MinColumns => (GridWidth + 459) / 460;
    int MaxColumns => Math.Max(1, GridWidth / 80);
    internal int ColumnsFor(int target) => Math.Clamp(GridWidth / target, MinColumns, MaxColumns);
    internal event Action? LayoutChanged;
    int wheelRemainder;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Application.AddMessageFilter(this);
    }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        Application.RemoveMessageFilter(this);
        base.OnHandleDestroyed(e);
    }

    // Wheel messages can target the focused search box even when the pointer is over the grid.
    public bool PreFilterMessage(ref Message message)
    {
        const int MouseWheel = 0x020A, ControlKey = 0x0008;
        if (message.Msg != MouseWheel || !Visible || !Enabled || Control.FromChildHandle(message.HWnd)?.FindForm() != FindForm()) return false;
        long flags = message.WParam.ToInt64();
        if ((flags & ControlKey) == 0) { wheelRemainder = 0; return false; }
        long xy = message.LParam.ToInt64();
        var cursor = PointToClient(new Point((short)xy, (short)(xy >> 16)));
        if (!ClientRectangle.Contains(cursor)) return false;
        WheelZoom((short)(flags >> 16), cursor);
        return true;
    }

    internal void WheelZoom(int delta, Point cursor)
    {
        wheelRemainder += delta;
        int steps = wheelRemainder / SystemInformation.MouseWheelScrollDelta;
        wheelRemainder %= SystemInformation.MouseWheelScrollDelta;
        if (steps != 0) StepZoom(steps, cursor);
    }

    internal void StepZoom(int steps, Point? cursor = null)
    {
        int next = Math.Clamp(cols - steps, MinColumns, MaxColumns);
        if (next != cols) SetSize(GridWidth / next, cursor);
    }

    internal void SetSize(int target, Point? cursor = null)
    {
        if (cursor == null) wheelRemainder = 0;
        if (side < 1) { Target = target; Arrange(); return; }
        var point = cursor ?? new Point(ClientSize.Width / 2, ClientSize.Height / 2);
        int index = Index(point);
        if (index < 0 && photos.Count > 0)
            index = Math.Min(photos.Count - 1, (point.Y - AutoScrollPosition.Y) / side * cols + cols - 1);
        double fraction = index < 0 ? 0 : Math.Clamp((point.Y - Tile(index).Top) / (double)side, 0, 1);
        Target = target;
        Arrange();
        if (index >= 0)
        {
            int y = index / cols * side + (int)Math.Round(fraction * side) - point.Y;
            AutoScrollPosition = new Point(0, Math.Max(0, y));
        }
        Invalidate();
    }

    internal bool CanEnlarge => cols > MinColumns;
    internal bool CanShrink => cols < MaxColumns;
    internal Rectangle PhotoBounds(int index) => Tile(index);
}
