using PhotoVault;

static class ZoomTests
{
    public static void Verify(MainWindow main, Wall wall, Photo seed)
    {
        var list=Enumerable.Range(0,300).Select(i=>seed with { Blob = i.ToString() }).ToList();
        var original=wall.LoadBytes;
        var data=File.ReadAllBytes(seed.Path);
        wall.LoadBytes=(_,ct)=>Task.FromResult(data);
        wall.Reset(list);
        wall.AutoScrollPosition=new Point(0, 2400);
        Application.DoEvents();
        var cursor=new Point(260, 210);
        int anchor=Enumerable.Range(0,list.Count).First(i=>wall.PhotoBounds(i).Contains(cursor));
        int medium=wall.Columns;
        wall.WheelZoom(60,cursor);
        if(wall.Columns!=medium) throw new Exception("fractional wheel");
        wall.WheelZoom(60,cursor);
        var tile=wall.PhotoBounds(anchor);
        if(wall.Columns!=medium-1 || tile.Top>cursor.Y || tile.Bottom<cursor.Y) throw new Exception("anchor");
        wall.WheelZoom(-120,cursor);
        if(wall.Columns!=medium)throw new Exception("reverse");
        wall.StepZoom(100);
        if(wall.CanEnlarge)throw new Exception("large limit");
        wall.StepZoom(-100);
        if(wall.CanShrink)throw new Exception("small limit");
        wall.SetSize(Wall.Small);
        int small=wall.Columns;
        wall.SetSize(Wall.Large);
        if(small<=medium || wall.Columns>=medium)throw new Exception("size presets");
        wall.SetSize(Wall.Medium);
        if(wall.Columns!=medium)throw new Exception("medium preset");
        var screen=wall.PointToScreen(cursor);
        var xy=(IntPtr)((screen.Y<<16)|(screen.X & 65535));
        var normal=Message.Create(main.Handle,0x20A,(IntPtr)(120<<16),xy);
        if(wall.PreFilterMessage(ref normal))throw new Exception("ordinary wheel handled");
        var ctrl=Message.Create(main.Handle,0x20A,(IntPtr)((120<<16)|8),xy);
        if(!wall.PreFilterMessage(ref ctrl)||wall.Columns!=medium-1)throw new Exception("ctrl wheel");
        wall.SetSize(Wall.Medium);
        wall.Reset([]);
        wall.LoadBytes=original;
        Console.WriteLine("PASS: Ctrl+wheel, ordinary wheel, partial deltas, scroll anchor, bounds, size presets");
    }
}
