using System.Windows.Media.Imaging;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;

namespace PhotoVault;

static class Images
{
    public static Bitmap Thumbnail(byte[] bytes)
    {
        // Ask Windows Imaging Component to scale JPEG data during decode, before allocating a full bitmap.
        if (bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255)
        {
            try
            {
                using var input = new MemoryStream(bytes, false);
                var frame = BitmapFrame.Create(input, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                int w = frame.PixelWidth, h = frame.PixelHeight;
                if ((long)w * h > 120_000_000) throw new InvalidDataException("图片尺寸超过预览上限");
                int orientation = (frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") is ushort o ? o : 1;
                using var content = new MemoryStream(bytes, false);
                var small = new BitmapImage();
                small.BeginInit();
                small.StreamSource = content;
                small.CacheOption = BitmapCacheOption.OnLoad;
                small.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (w >= h) small.DecodePixelWidth = Math.Min(w, 384);
                else small.DecodePixelHeight = Math.Min(h, 384);
                small.EndInit();
                var converted = new FormatConvertedBitmap(small, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                var bmp = new Bitmap(converted.PixelWidth, converted.PixelHeight, PixelFormat.Format32bppArgb);
                try
                {
                    var bits = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, bmp.PixelFormat);
                    try { converted.CopyPixels(System.Windows.Int32Rect.Empty, bits.Scan0, bits.Stride * bmp.Height, bits.Stride); }
                    finally { bmp.UnlockBits(bits); }
                    if (orientation > 1) bmp.RotateFlip(Rotation(orientation));
                    return bmp;
                }
                catch { bmp.Dispose(); throw; }
            }
            catch (Exception e) when (e is not (InvalidDataException or OutOfMemoryException))
            {
                // Unusual JPEG metadata or a missing codec can still be handled by GDI+.
            }
        }
        return Decode(bytes, 384, default).Item1;
    }
    static RotateFlipType Rotation(int o) => o switch
    {
        2 => RotateFlipType.RotateNoneFlipX,
        3 => RotateFlipType.Rotate180FlipNone,
        4 => RotateFlipType.Rotate180FlipX,
        5 => RotateFlipType.Rotate90FlipX,
        6 => RotateFlipType.Rotate90FlipNone,
        7 => RotateFlipType.Rotate270FlipX,
        8 => RotateFlipType.Rotate270FlipNone,
        _ => RotateFlipType.RotateNoneFlipNone
    };
    public const string Filter = "照片和视频|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.mp4;*.mov;*.m4v;*.avi;*.mkv;*.webm;*.wmv;*.flv;*.3gp;*.mpg;*.mpeg;*.m2ts;*.mts;*.ts;*.rmvb";
    static string Tag(Image im, int id)
    {
        try { return Encoding.UTF8.GetString(im.GetPropertyItem(id)!.Value!).Trim('\0', ' '); }
        catch { return ""; }
    }
    static DateTime Date(Image im, DateTime fallback) => DateTime.TryParseExact(Tag(im, 36867), "yyyy:MM:dd HH:mm:ss", null, System.Globalization.DateTimeStyles.None, out var date) ? date : fallback;
    public static (Bitmap, string, DateTime) Decode(byte[] bytes, int max, DateTime fallback)
    {
        using var stream = new MemoryStream(bytes);
        using var im = Image.FromStream(stream);
        if ((long)im.Width * im.Height > 120_000_000) throw new Exception("像素超过预览上限。");
        var date = Date(im, fallback);
        var model = Tag(im, 272);
        if (im.PropertyIdList.Contains(274))
        {
            var o = im.GetPropertyItem(274)?.Value?[0] ?? 0;
            im.RotateFlip(Rotation(o));
        }
        var scale = Math.Min(1d, max / (double)Math.Max(im.Width, im.Height));
        var result = new Bitmap(Math.Max(1, (int)(im.Width * scale)), Math.Max(1, (int)(im.Height * scale)));
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(im, 0, 0, result.Width, result.Height);
        var info = $"{im.Width} × {im.Height}    ·    {bytes.Length / 1048576d:0.00} MB";
        if (date != default) info += $"    ·    {date:yyyy/MM/dd HH:mm}";
        if (model != "") info += "    ·    " + model;
        return (result, info, date);
    }
    public static (byte[], DateTime) Encode(byte[] bytes, DateTime fallback)
    {
        var (bitmap, _, date) = Decode(bytes, 384, fallback);
        using (bitmap) using (var output = new MemoryStream())
        {
            bitmap.Save(output, ImageFormat.Jpeg);
            return (output.ToArray(), date);
        }
    }
}
