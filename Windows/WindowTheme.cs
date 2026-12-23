using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Luminous
{
    // Applies the native Windows 11 dark title bar and provides a lightweight
    // occlusion probe used to stop the editor preview when it is fully hidden
    // behind another window (the Windows counterpart of NSWindow occlusion).
    static class WindowTheme
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hwnd);

        public static void ApplyDarkTitleBar(Window window)
        {
            if (window == null) return;
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            try
            {
                int enabled = 1;
                // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE on current Win10/11;
                // 19 is the pre-20H1 attribute number.
                if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
            }
            catch (Exception) { }
        }

        public static bool IsCoveredByForeground(Window window)
        {
            if (window == null || !window.IsVisible || window.WindowState == WindowState.Minimized) return true;
            try
            {
                IntPtr self = new WindowInteropHelper(window).Handle;
                IntPtr foreground = GetForegroundWindow();
                if (self == IntPtr.Zero || foreground == IntPtr.Zero) return false;
                if (foreground == self) return false;
                // An owned dialog (settings / save prompt) has our editor as its
                // owner and cannot be mistaken for a foreign window covering it.
                if (GetAncestor(foreground, GA_ROOTOWNER) == self) return false;
                if (!IsWindowVisible(foreground)) return false;
                RECT own, front;
                if (!GetWindowRect(self, out own) || !GetWindowRect(foreground, out front)) return false;
                int width = own.Right - own.Left, height = own.Bottom - own.Top;
                if (width <= 0 || height <= 0) return false;
                return front.Left <= own.Left && front.Top <= own.Top
                    && front.Right >= own.Right && front.Bottom >= own.Bottom;
            }
            catch (Exception) { return false; }
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        const uint GA_ROOTOWNER = 3;
    }
}
