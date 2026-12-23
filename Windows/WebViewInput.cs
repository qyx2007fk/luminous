using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Luminous
{
    // WebView2CompositionControl renders through DirectComposition, but the
    // WebView2 runtime still creates a visible top-level Chrome_WidgetWin_1
    // input proxy for each composition controller. Once the wallpaper host is
    // parented below the desktop icons, that proxy remains a top-level window
    // above Progman and consumes clicks intended for the desktop.
    // Luminous already polls the cursor and injects pointer state into its
    // wallpapers itself, so its WebView2 proxies must be click-through.
    static class WebViewInput
    {
        delegate bool EnumWindowsProc(IntPtr window, IntPtr context);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc callback, IntPtr context);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr window, StringBuilder name, int maxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetStyle(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        static extern int SetStyle(IntPtr window, int index, int value);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
            int width, int height, uint flags);

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TRANSPARENT = 0x00000020;
        const int WS_EX_NOACTIVATE = 0x08000000;
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint SWP_FRAMECHANGED = 0x0020;
        const string ProxyClass = "Chrome_WidgetWin_1";
        const string HostPrefix = "luminous.host/";

        public static void EnsurePassThrough()
        {
            EnumWindows((window, context) =>
            {
                if (!IsWindowVisible(window)) return true;
                var cls = new StringBuilder(64);
                GetClassName(window, cls, cls.Capacity);
                if (!string.Equals(cls.ToString(), ProxyClass, StringComparison.Ordinal)) return true;
                var title = new StringBuilder(512);
                GetWindowText(window, title, title.Capacity);
                if (!title.ToString().StartsWith(HostPrefix, StringComparison.OrdinalIgnoreCase)) return true;

                int style = GetStyle(window, GWL_EXSTYLE);
                if ((style & WS_EX_TRANSPARENT) != 0) return true;
                int previous = SetStyle(window, GWL_EXSTYLE, style | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
                if (previous == 0 && Marshal.GetLastWin32Error() != 0)
                {
                    Diag.Log("input", "Cannot make WebView2 proxy click-through hwnd=0x" +
                        window.ToInt64().ToString("X"));
                    return true;
                }
                if (!SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED))
                {
                    Diag.Log("input", "Cannot apply WebView2 proxy frame change hwnd=0x" +
                        window.ToInt64().ToString("X"));
                    return true;
                }
                Diag.Log("input", "WebView2 proxy click-through hwnd=0x" + window.ToInt64().ToString("X") +
                    " ex=0x" + GetStyle(window, GWL_EXSTYLE).ToString("X8"));
                return true;
            }, IntPtr.Zero);
        }
    }
}
