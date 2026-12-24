using System.Runtime.InteropServices;
namespace PhotoVault;

static class VideoCover
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        void GetImage(Size size, uint flags, out IntPtr bitmap);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr bind, ref Guid iid, out IShellItemImageFactory factory);
    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);

    public static byte[]? Read(string path)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item);
            try
            {
                item.GetImage(new Size(384, 384), 8, out var handle); // SIIGBF_THUMBNAILONLY
                try
                {
                    using var bitmap = Bitmap.FromHbitmap(handle);
                    using var buffer = new MemoryStream();
                    bitmap.Save(buffer, System.Drawing.Imaging.ImageFormat.Jpeg);
                    return buffer.ToArray();
                }
                finally { DeleteObject(handle); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch (COMException) { return null; }
    }
}
