using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Luminous
{
    // Produces the same kind of *.thumb.jpg cover used by the macOS build.
    // Windows' registered shell thumbnail providers cover H.264/HEVC MP4/MOV
    // and WebM when the matching Media Foundation/WebView codecs are present;
    // failures are non-fatal and callers keep using the bundled app icon.
    static class VideoThumbnails
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int Cx, Cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext,
            ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr hObject);

        const int SIIGBF_BIGGERSIZEOK = 0x1;
        const int SIIGBF_THUMBNAILONLY = 0x8;

        public static BitmapSource ExtractFrame(string videoPath, int width, int height)
        {
            if (string.IsNullOrEmpty(videoPath) || !File.Exists(videoPath)) return null;
            Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            IShellItemImageFactory factory = null;
            IntPtr hBitmap = IntPtr.Zero;
            try
            {
                int hr = SHCreateItemFromParsingName(Path.GetFullPath(videoPath), IntPtr.Zero, ref iid, out factory);
                if (hr != 0 || factory == null) return null;
                // Thumbnail-only forbids the shell silently returning a generic
                // file icon. Allow providers to return a frame larger than asked.
                hr = factory.GetImage(new SIZE { Cx = Math.Max(320, width), Cy = Math.Max(180, height) },
                    SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero) return null;
                BitmapSource frame = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero,
                    Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                frame.Freeze();
                return frame;
            }
            catch (Exception) { return null; }
            finally
            {
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (factory != null) Marshal.ReleaseComObject(factory);
            }
        }

        public static bool Create(string videoPath, string destination)
        {
            BitmapSource frame = ExtractFrame(videoPath, 1280, 720);
            if (frame == null) return false;
            try
            {
                string temp = destination + ".tmp";
                var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
                encoder.Frames.Add(BitmapFrame.Create(frame));
                using (var output = File.Create(temp)) encoder.Save(output);
                if (File.Exists(destination)) File.Delete(destination);
                File.Move(temp, destination);
                return true;
            }
            catch (Exception)
            {
                try { if (File.Exists(destination + ".tmp")) File.Delete(destination + ".tmp"); }
                catch (Exception) { }
                return false;
            }
        }
    }
}
