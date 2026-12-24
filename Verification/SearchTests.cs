using PhotoVault;
using System.Drawing.Imaging;

static class SearchTests
{
    static byte[] Shape(bool circle)
    {
        using var image = new Bitmap(480, 480);
        using var g = Graphics.FromImage(image);
        g.Clear(Color.White);
        if (circle) g.FillEllipse(Brushes.Red, 66, 66, 348, 348);
        else g.FillRectangle(Brushes.Blue, 66, 66, 348, 348);
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
    public static void Verify(string temp)
    {
        using var engine = new Recognition();
        var screenshot = engine.Analyze(File.ReadAllBytes("screenshots/drive2.png"), default);
        Console.WriteLine("OCR " + screenshot.Text[..Math.Min(80, screenshot.Text.Length)]);
        if (!screenshot.Text.Contains("网盘")) throw new Exception("OCR");
        var red = engine.Analyze(Shape(true), default);
        var blue = engine.Analyze(Shape(false), default);
        foreach (string text in new[] {"白色背景上的红色圆形","一个蓝色的正方形"})
        {
            var q = engine.Query(text);
            float Score(Features f) => f.Vector.Zip(q, (a,b) => a*b).Sum();
            Console.WriteLine($"{text} red={Score(red)} blue={Score(blue)} screenshot={Score(screenshot)}");
            if ((Score(red) > Score(blue)) != text.Contains("红")) throw new Exception("semantic ranking");
        }
        var photo = new Photo("test.png", 1, DateTime.Now);
        var path = Path.Combine(temp, "test.db");
        using (var db = new SearchIndex(path)) db.Put("local", photo, screenshot);
        using var reopened = new SearchIndex(path);
        var cached = reopened.Find("local", photo);
        if (cached?.Text != screenshot.Text || !cached.Vector.SequenceEqual(screenshot.Vector) ||
            reopened.Find("other", photo) != null || reopened.Find("local", photo with { Size = 2 }) != null)
            throw new Exception("cache");
        reopened.Dispose();
        File.Delete(path);
        Console.WriteLine("PASS: OCR / Chinese-CLIP / SQLite reopen / scope isolation / invalidation");
    }

    static void Until(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Application.DoEvents();
            Thread.Sleep(15);
            if (timer.Elapsed.TotalSeconds > 45) throw new TimeoutException("Search UI");
        }
    }
    public static void VerifyWindow(string temp)
    {
        var files = new[] { Path.Combine(temp, "01.png"), Path.Combine(temp, "02.png"), Path.Combine(temp, "03.png") };
        File.WriteAllBytes(files[0], Shape(true));
        File.WriteAllBytes(files[1], Shape(false));
        File.Copy("screenshots/drive2.png", files[2]);
        using (var form = new MainWindow(temp))
        {
            form.Show();
            form.ImportPaths(files);
            Until(() => form.Results.Count == 3);
            var job = form.BuildIndex(form.Results.ToArray());
            Until(() => job.IsCompleted);
            job.GetAwaiter().GetResult();
            var input = form.Controls.OfType<AntdUI.Panel>().SelectMany(p => p.Controls.OfType<AntdUI.Input>()).Single();
            input.Text = "一个蓝色的正方形";
            input.Text = "白色背景上的红色圆形";
            Until(() => form.Results.Count == 1 && form.Results[0].Path == files[0]);
            for (int i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(15); }
            Program.Capture(form, "smart-search");
            var online = OnlineTests.VerifyIndex(form, Shape(false), temp);
            Until(() => online.IsCompleted);
            online.GetAwaiter().GetResult();
            form.Close();
        }
        using (var form = new MainWindow(temp))
        {
            form.Show();
            form.ImportPaths(files);
            Until(() => form.Results.Count == 3);
            form.Controls.OfType<AntdUI.Panel>().SelectMany(p => p.Controls.OfType<AntdUI.Checkbox>()).Single().Checked = false;
            form.Controls.OfType<AntdUI.Panel>().SelectMany(p => p.Controls.OfType<AntdUI.Input>()).Single().Text = "百度网盘";
            Until(() => form.Results.Count == 1 && form.Results[0].Path == files[2]);
            form.Close();
        }
        foreach (var file in files) File.Delete(file);
        File.Delete(Path.Combine(temp, "search-v1.sqlite"));
        Console.WriteLine("PASS: smart index / latest query / natural language wall / OCR after restart");
    }
}
