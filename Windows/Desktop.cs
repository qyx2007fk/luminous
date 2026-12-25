using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Luminous
{
    // Explorer uses a sibling WorkerW on Windows 10 / 11 (<= 23H2) and a
    // WS_EX_NOREDIRECTIONBITMAP Progman with child SHELLDLL_DefView + WorkerW
    // on Windows 11 24H2+ raised desktop layouts. The latter requires every
    // child of Progman to be a WS_EX_LAYERED window.
    sealed class Desktop : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct WinPoint { public int X, Y; }
        delegate bool EnumProc(IntPtr window, IntPtr context);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string type, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string type, string title);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumProc callback, IntPtr context);
        [DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr wParam,
            IntPtr lParam, int flags, int timeout, out IntPtr result);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool ScreenToClient(IntPtr window, ref WinPoint point);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, int flags);
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr window, IntPtr updateRect, IntPtr updateRegion, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")]
        public static extern IntPtr RegisterPowerSettingNotification(IntPtr window, ref Guid setting, int flags);
        [DllImport("user32.dll")]
        public static extern bool UnregisterPowerSettingNotification(IntPtr registration);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr GetParent(IntPtr window);
        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetParent(IntPtr window, IntPtr parent);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        static extern int SetStyle(IntPtr window, int index, int value);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetStyle(IntPtr window, int index);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);
        [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindow(int exStyle, string className, string windowName, int style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyWindow(IntPtr window);

        const int GWL_STYLE = -16;
        const int GWL_EXSTYLE = -20;
        const int WS_CHILD = 0x40000000;
        const int WS_VISIBLE = 0x10000000;
        const int WS_CLIPSIBLINGS = 0x04000000;
        const int WS_CLIPCHILDREN = 0x02000000;
        const int WS_POPUP = unchecked((int)0x80000000);
        const int WS_CAPTION = 0x00C00000;
        const int WS_THICKFRAME = 0x00040000;
        const int WS_MINIMIZEBOX = 0x00020000;
        const int WS_MAXIMIZEBOX = 0x00010000;
        const int WS_SYSMENU = 0x00080000;
        const int WS_BORDER = 0x00800000;
        const int WS_DLGFRAME = 0x00400000;

        const int WS_EX_TRANSPARENT = 0x00000020;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_APPWINDOW = 0x00040000;
        const int WS_EX_LAYERED = 0x00080000;
        const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        const int WS_EX_NOACTIVATE = 0x08000000;
        const uint LWA_ALPHA = 0x02;

        const int SW_HIDE = 0;
        const int SW_SHOWNOACTIVATE = 4;
        const int SWP_NOSIZE = 0x0001;
        const int SWP_NOMOVE = 0x0002;
        const int SWP_NOACTIVATE = 0x0010;
        const int SWP_FRAMECHANGED = 0x0020;
        const int SWP_SHOWWINDOW = 0x0040;
        const uint RDW_INVALIDATE = 0x0001;
        const uint RDW_ERASE = 0x0004;
        const uint RDW_ALLCHILDREN = 0x0080;
        const uint RDW_UPDATENOW = 0x0100;

        readonly List<Window> pageWindows = new List<Window>();
        readonly List<IntPtr> layers = new List<IntPtr>();
        readonly List<HwndSource> windows = new List<HwndSource>();
        readonly List<Wallpaper> views = new List<Wallpaper>();
        IntPtr host;
        IntPtr icons;
        IntPtr background;
        bool layered;

        public bool Attached
        {
            get { return windows.Count != 0 && IsWindow(host) && windows.TrueForAll(w => !w.IsDisposed && IsWindow(w.Handle)); }
        }

        public Wallpaper PrimaryView
        {
            get { return views.Count > 0 ? views[0] : null; }
        }

        static Win32Exception NativeError(string action)
        {
            int error = Marshal.GetLastWin32Error();
            return new Win32Exception(error, action + "：" + new Win32Exception(error).Message);
        }

        // Windows 11 26H2 rejects WS_EX_LAYERED changes on WPF's HWND, so the
        // window directly under Progman has to be a plain native window. It is
        // created as a top-level layered window first (CreateWindowEx refuses
        // WS_EX_LAYERED + WS_CHILD at creation on current builds) and then
        // reparented, exactly like Explorer's own desktop children.
        IntPtr CreateLayer(int x, int y, int width, int height)
        {
            Diag.Log("desktop", "CreateLayer host=0x" + host.ToInt64().ToString("X") + " icons=0x" + icons.ToInt64().ToString("X") + " background=0x" + background.ToInt64().ToString("X") + " layered=" + layered + " rect=" + x + "," + y + " " + width + "x" + height);
            IntPtr layer = CreateWindow(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                "STATIC", "", WS_POPUP | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
                -32000, -32000, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (layer == IntPtr.Zero) throw NativeError("无法创建桌面壁纸图层");
            Diag.Log("desktop", "CreateWindow ok 0x" + layer.ToInt64().ToString("X"));
            layers.Add(layer);
            if (!SetLayeredWindowAttributes(layer, 0, 255, LWA_ALPHA))
                throw NativeError("无法设置桌面壁纸图层透明度");
            int style = GetStyle(layer, GWL_STYLE);
            style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_BORDER | WS_DLGFRAME);
            style |= WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN;
            int oldStyle = SetStyle(layer, GWL_STYLE, style);
            int styleErr = Marshal.GetLastWin32Error();
            IntPtr oldParent = SetParent(layer, host);
            int parentErr = Marshal.GetLastWin32Error();
            IntPtr nowParent = GetParent(layer);
            Diag.Log("desktop", "SetStyle old=0x" + oldStyle.ToString("X8") + " err=" + styleErr + " SetParent old=0x" + oldParent.ToInt64().ToString("X") + " err=" + parentErr + " nowParent=0x" + nowParent.ToInt64().ToString("X"));
            if (nowParent != host) throw new Win32Exception(parentErr, "无法把桌面壁纸图层添加到桌面：" + new Win32Exception(parentErr).Message);
            bool positioned = SetWindowPos(layer, icons, x, y, width, height,
                SWP_SHOWWINDOW | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            int posErr = Marshal.GetLastWin32Error();
            Diag.Log("desktop", "SetWindowPos ok=" + positioned + " err=" + posErr + " after=0x" + icons.ToInt64().ToString("X"));
            if (!positioned) throw new Win32Exception(posErr, "无法定位桌面壁纸图层：" + new Win32Exception(posErr).Message);
            return layer;
        }

        static IntPtr FindWorkerBehindIcons()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((top, context) => {
                if (FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                {
                    found = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        void FindHost()
        {
            host = IntPtr.Zero;
            icons = IntPtr.Zero;
            background = IntPtr.Zero;
            layered = false;

            IntPtr shell = FindWindow("Progman", null);
            if (shell == IntPtr.Zero) throw new InvalidOperationException("请先启动 Windows 资源管理器。");

            IntPtr view = FindWindowEx(shell, IntPtr.Zero, "SHELLDLL_DefView", null);
            IntPtr worker = FindWindowEx(shell, IntPtr.Zero, "WorkerW", null);
            bool raised = (GetStyle(shell, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
            if (view != IntPtr.Zero && raised && worker == IntPtr.Zero)
            {
                // A raised Progman can outlive its background WorkerW (for
                // example after Explorer restarts). Without it the icons view
                // paints over the wallpaper layer even though the layer window
                // exists and renders. Ask Explorer to recreate the backing
                // WorkerW before mounting into Progman.
                IntPtr ignored;
                SendMessageTimeout(shell, 0x052C, new IntPtr(0x0D), IntPtr.Zero, 2, 1000, out ignored);
                SendMessageTimeout(shell, 0x052C, new IntPtr(0x0D), new IntPtr(1), 2, 1000, out ignored);
                worker = FindWindowEx(shell, IntPtr.Zero, "WorkerW", null);
                Diag.Log("desktop", "Ensure raised WorkerW=0x" + worker.ToInt64().ToString("X"));
            }
            // An already-raised Progman (Win11 24H2+) is the live wallpaper
            // host. Reuse it as-is; the undocumented discovery/creation
            // messages are only for layouts that are not ready yet.
            if (view != IntPtr.Zero && raised)
            {
                Diag.Log("desktop", "FindHost reuse raised view=0x" + view.ToInt64().ToString("X") + " worker=0x" + worker.ToInt64().ToString("X"));
                host = shell;
                icons = view;
                background = worker;
                layered = true;
                return;
            }

            IntPtr sibling = FindWorkerBehindIcons();
            if (sibling != IntPtr.Zero)
            {
                Diag.Log("desktop", "FindHost reuse sibling=0x" + sibling.ToInt64().ToString("X"));
                host = sibling;
                icons = IntPtr.Zero;
                background = IntPtr.Zero;
                layered = (GetStyle(host, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
                ShowWindow(host, SW_SHOWNOACTIVATE);
                return;
            }

            // No usable host exists yet: ask Explorer to create one. Doing
            // this on every Mount would risk rebuilding WorkerW under an
            // already-mounted live wallpaper.
            IntPtr result;
            SendMessageTimeout(shell, 0x052C, new IntPtr(0x0D), IntPtr.Zero, 2, 1000, out result);
            SendMessageTimeout(shell, 0x052C, new IntPtr(0x0D), new IntPtr(1), 2, 1000, out result);
            view = FindWindowEx(shell, IntPtr.Zero, "SHELLDLL_DefView", null);
            worker = FindWindowEx(shell, IntPtr.Zero, "WorkerW", null);
            raised = (GetStyle(shell, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
            if (view != IntPtr.Zero && (worker != IntPtr.Zero || raised))
            {
                Diag.Log("desktop", "FindHost created raised view=0x" + view.ToInt64().ToString("X") + " worker=0x" + worker.ToInt64().ToString("X"));
                host = shell;
                icons = view;
                background = worker;
                layered = true;
                return;
            }
            sibling = FindWorkerBehindIcons();
            if (sibling == IntPtr.Zero)
            {
                // Fallback for older Windows 10 Explorer builds that respond to (0, 0).
                SendMessageTimeout(shell, 0x052C, IntPtr.Zero, IntPtr.Zero, 2, 1000, out result);
                view = FindWindowEx(shell, IntPtr.Zero, "SHELLDLL_DefView", null);
                worker = FindWindowEx(shell, IntPtr.Zero, "WorkerW", null);
                raised = (GetStyle(shell, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
                if (view != IntPtr.Zero && (worker != IntPtr.Zero || raised))
                {
                    host = shell;
                    icons = view;
                    background = worker;
                    layered = true;
                    return;
                }
                sibling = FindWorkerBehindIcons();
            }

            if (sibling != IntPtr.Zero)
            {
                Diag.Log("desktop", "FindHost sibling=0x" + sibling.ToInt64().ToString("X") + " layered=" + ((GetStyle(sibling, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0));
                host = sibling;
                icons = IntPtr.Zero;
                background = IntPtr.Zero;
                layered = (GetStyle(host, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
                ShowWindow(host, SW_SHOWNOACTIVATE);
                return;
            }

            // Fallback when Windows visual animations are disabled and Explorer keeps
            // SHELLDLL_DefView directly inside Progman without spawning a WorkerW.
            if (view != IntPtr.Zero)
            {
                host = shell;
                icons = view;
                background = IntPtr.Zero;
                layered = true;
                return;
            }

            throw new InvalidOperationException("无法找到桌面图层。请重启资源管理器后重新应用壁纸。");
        }

        public void Mount(Scene scene, BitmapSource image, Preferences prefs)
        {
            FindHost();
            try
            {
                foreach (var screen in Screen.AllScreens)
                {
                    var area = screen.Bounds;
                    var p = new WinPoint { X = area.Left, Y = area.Top };
                    if (!ScreenToClient(host, ref p)) throw NativeError("无法定位桌面壁纸");

                    var view = new Wallpaper { IsHitTestVisible = false };
                    views.Add(view);

                    // Create a borderless top-level window off-screen first so WPF
                    // initializes its visual tree and HWND cleanly without cross-process
                    // CreateWindowEx(WS_CHILD) failures or Show() clobbering styles.
                    var page = new Window {
                        WindowStyle = WindowStyle.None,
                        ResizeMode = ResizeMode.NoResize,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        Background = Brushes.Black,
                        Left = -32000,
                        Top = -32000,
                        Width = 1,
                        Height = 1,
                        Content = view
                    };
                    pageWindows.Add(page);
                    page.Show();

                    var handle = new WindowInteropHelper(page).Handle;
                    if (handle == IntPtr.Zero) throw new Win32Exception();

                    // Never touch WS_EX_LAYERED on a WPF HWND. WPF removes the
                    // style (and SetLayeredWindowAttributes then fails with
                    // ERROR_INVALID_PARAMETER) on Windows 11 26H2. Instead the
                    // raised-desktop path puts the page inside a native layered
                    // layer; classic layouts parent the page directly to WorkerW.
                    int exStyle = GetStyle(handle, GWL_EXSTYLE);
                    exStyle &= ~WS_EX_APPWINDOW;
                    exStyle |= WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW;
                    SetStyle(handle, GWL_EXSTYLE, exStyle);

                    int style = GetStyle(handle, GWL_STYLE);
                    style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_BORDER | WS_DLGFRAME);
                    style |= WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN;
                    SetStyle(handle, GWL_STYLE, style);

                    IntPtr layer = layered ? CreateLayer(p.X, p.Y, area.Width, area.Height) : IntPtr.Zero;
                    IntPtr parent = layer != IntPtr.Zero ? layer : host;
                    SetParent(handle, parent);
                    if (GetParent(handle) != parent) throw NativeError("无法把壁纸渲染窗口添加到桌面");

                    var source = HwndSource.FromHwnd(handle);
                    if (source == null) throw new InvalidOperationException("无法创建壁纸渲染窗口。");
                    if (source.CompositionTarget != null)
                    {
                        var toDip = source.CompositionTarget.TransformFromDevice;
                        page.Width = area.Width * toDip.M11;
                        page.Height = area.Height * toDip.M22;
                    }

                    if (!SetWindowPos(handle, layer != IntPtr.Zero ? IntPtr.Zero : icons,
                        layer != IntPtr.Zero ? 0 : p.X, layer != IntPtr.Zero ? 0 : p.Y,
                        area.Width, area.Height,
                        SWP_SHOWWINDOW | SWP_NOACTIVATE | SWP_FRAMECHANGED))
                        throw NativeError("无法显示桌面壁纸");

                    windows.Add(source);

                    // Render after reparenting & sizing so WebView2CompositionControl
                    // initializes directly on the final desktop HWND.
                    view.ApplyPreferences(prefs);
                    view.Render(scene, image);
                }

                // Keep Explorer's static wallpaper WorkerW below our live wallpaper planes.
                if (background != IntPtr.Zero)
                    SetWindowPos(background, new IntPtr(1), 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
            }
            catch (Exception ex) { Diag.Log("desktop", "Mount failed: " + ex); Dispose(); throw; }
        }

        public void ApplyPreferences(Preferences prefs)
        {
            foreach (var view in views) view.ApplyPreferences(prefs);
        }

        public void SetSceneProps(List<SceneProp> props)
        {
            foreach (var view in views) view.SetSceneProps(props);
        }

        public void SendAudio(AudioTelemetry frame)
        {
            foreach (var view in views) view.SendAudio(frame);
        }

        public void SendMedia(MediaTelemetry info)
        {
            foreach (var view in views) view.SendMedia(info);
        }

        public void Pause(bool pause)
        {
            foreach (var view in views) view.Pause(pause);
        }

        public void Dispose()
        {
            foreach (var layer in layers) if (IsWindow(layer)) ShowWindow(layer, SW_HIDE);
            foreach (var view in views) view.Dispose();
            foreach (var page in pageWindows)
            {
                var handle = new WindowInteropHelper(page).Handle;
                if (handle != IntPtr.Zero)
                {
                    ShowWindow(handle, SW_HIDE);
                    SetParent(handle, IntPtr.Zero);
                }
                if (page.IsLoaded) page.Close();
            }
            pageWindows.Clear();
            foreach (var window in windows) if (!window.IsDisposed) window.Dispose();
            views.Clear();
            windows.Clear();
            foreach (var layer in layers)
            {
                if (layer == IntPtr.Zero || !IsWindow(layer)) continue;
                SetParent(layer, IntPtr.Zero);
                DestroyWindow(layer);
            }
            layers.Clear();
            if (host != IntPtr.Zero && IsWindow(host))
                RedrawWindow(host, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
        }
    }
}
