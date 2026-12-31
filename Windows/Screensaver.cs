using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Luminous
{
    // Windows never animates the native LogonUI / LockApp image. Luminous.scr
    // is the companion executable that Windows starts as a secure screensaver
    // while the session is locked. It replays the exact lock-screen scene
    // (full-resolution WebView2 / WebGL / 2.5D / video) on every display and
    // exits on the first user input or as soon as Luminous removes the lock
    // marker on unlock.
    static class ScreensaverHost
    {
        [StructLayout(LayoutKind.Sequential)]
        struct LastInputInfo
        {
            public uint Size;
            public uint Tick;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LastInputInfo info);
        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out NativePoint point);
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool GetUserObjectInformation(IntPtr obj, int index, StringBuilder info, int length, out int needed);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("kernel32.dll")]
        static extern uint GetTickCount();

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        static extern int SetWindowLong(IntPtr window, int index, int value);

        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr window, int index);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
            int width, int height, uint flags);

        const int GwlExStyle = -20;
        const int WsExToolWindow = 0x00000080;
        const int WsExNoActivate = 0x08000000;
        const int SwpNoActivate = 0x0010;
        const int SwpShowWindow = 0x0040;
        const int SwpFrameChanged = 0x0020;

        static readonly IntPtr HwndTopmost = new IntPtr(-1);

        // Returns "s" for a screensaver run, "p" for the Control Panel preview
        // invocation, or null for the normal editor / agent launch.
        public static string InvocationMode(string[] args)
        {
            if (args == null || args.Length == 0) return null;
            string first = (args[0] ?? "").Trim();
            if (string.Equals(first, "/s", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(first, "-s", StringComparison.OrdinalIgnoreCase))
                return "s";
            if (string.Equals(first, "/p", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(first, "-p", StringComparison.OrdinalIgnoreCase))
                return "p";
            return null;
        }

        public static void Run()
        {
            LockScreenManager manager = LockScreenManager.Shared;
            try
            {
                if (!manager.IsScreensaverActive)
                {
                    // Self-heal after an editor crash: if our secure screensaver
                    // is still registered but the locked-session marker is gone
                    // (or belongs to a dead process), put the original settings
                    // back instead of leaving the user's screensaver hijacked.
                    if (manager.HasPendingScreenSaverRestore) manager.RestoreOriginalScreenSaver();
                    LockScreenManager.Note("screensaver ignored: not active");
                    return;
                }
                Scene scene = manager.CurrentDynamicScene;
                if (scene == null || !scene.IsValid())
                {
                    LockScreenManager.Note("screensaver ignored: scene unavailable");
                    return;
                }
                LockScreenManager.Note("screensaver starting: " + scene.Name);

                // Do not share the editor's WebView2 user-data folder: the
                // screensaver is a second process and Chromium profile locks
                // would make initialization flaky while the desktop is locked.
                LocalPage.SetEnvironmentFolder(Path.Combine(Store.Folder, "WebView2Screensaver"));
                Preferences prefs = Store.Read().Settings ?? new Preferences();

                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var windows = new List<Window>();
                var views = new List<Wallpaper>();
                try
                {
                    foreach (Forms.Screen screen in Forms.Screen.AllScreens)
                    {
                        var bounds = screen.Bounds;
                        var view = new Wallpaper { IsHitTestVisible = false, Cursor = System.Windows.Input.Cursors.None };
                        view.ApplyPreferences(prefs);
                        try { view.Render(scene.Copy(), scene.Picture(3840)); }
                        catch (Exception ex) { Diag.Log("screensaver", "Scene render failed: " + ex.Message); }

                        var window = new Window {
                            Title = "Luminous",
                            WindowStyle = WindowStyle.None,
                            ResizeMode = ResizeMode.NoResize,
                            ShowInTaskbar = false,
                            ShowActivated = false,
                            Topmost = true,
                            Background = Brushes.Black,
                            Cursor = System.Windows.Input.Cursors.None,
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = -32000,
                            Top = -32000,
                            Width = 1,
                            Height = 1,
                            Content = view
                        };
                        var screenBounds = bounds;
                        window.SourceInitialized += (o, e) => {
                            IntPtr handle = new WindowInteropHelper(window).Handle;
                            if (handle == IntPtr.Zero) return;
                            int exStyle = GetWindowLong(handle, GwlExStyle);
                            SetWindowLong(handle, GwlExStyle,
                                (exStyle | WsExToolWindow | WsExNoActivate) & ~0x00040000);
                            Position(handle, screenBounds);
                        };
                        windows.Add(window);
                        views.Add(view);
                        window.Show();
                        IntPtr shown = new WindowInteropHelper(window).Handle;
                        if (shown != IntPtr.Zero) Position(shown, screenBounds);
                    }
                }
                catch (Exception ex)
                {
                    Diag.Log("screensaver", "Window creation failed: " + ex.Message);
                    foreach (var window in windows) { try { window.Close(); } catch (Exception) { } }
                    foreach (var view in views) { try { view.Dispose(); } catch (Exception) { } }
                    return;
                }

                if (windows.Count == 0)
                {
                    LockScreenManager.Note("screensaver ignored: no displays");
                    foreach (var view in views) { try { view.Dispose(); } catch (Exception) { } }
                    return;
                }

                // Dismiss on clicks / keys, but keep the animation alive for
                // pure pointer movement while the ScreenSaver desktop is still
                // in front. If Winlogon has already switched desktops, report
                // the final input tick so the monitor can re-arm the animation
                // after the pointer settles (see LockScreenManager.StartLockMonitor).
                string startedMarker = Path.Combine(Store.Folder, "LockScreen", "screensaver.started");
                string exitMarker = Path.Combine(Store.Folder, "LockScreen", "screensaver.exit");
                Process currentProcess = Process.GetCurrentProcess();
                try
                {
                    File.WriteAllText(startedMarker,
                        currentProcess.Id.ToString() + "\n" + currentProcess.ProcessName);
                }
                catch (Exception) { }

                var lastInfo = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
                uint lastTick = GetLastInputInfo(ref lastInfo) ? lastInfo.Tick : 0u;
                NativePoint lastCursor;
                bool cursorSeen = GetCursorPos(out lastCursor);
                AnyMouseButtonActivity(); // prime the "pressed since" bits
                bool pendingHiddenMouse = false;
                uint hiddenMouseSince = 0;
                uint hiddenMouseTick = 0;
                string stopReason = "unknown";
                uint stopTick = 0;
                bool shutdownRequested = false;
                var watcher = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                watcher.Tick += (o, e) => {
                    if (shutdownRequested) return;
                    if (!manager.IsScreensaverActive)
                    {
                        stopReason = "lock ended";
                        stopTick = 0;
                        shutdownRequested = true;
                        app.Shutdown();
                        return;
                    }

                    bool actionNow = AnyMouseButtonActivity();
                    var current = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
                    if (!GetLastInputInfo(ref current)) return;
                    NativePoint cursor;
                    bool cursorNow = GetCursorPos(out cursor);
                    string desktop = InputDesktopName();
                    bool ourDesktopActive = string.Equals(desktop, "Screen-saver", StringComparison.OrdinalIgnoreCase);
                    uint now = GetTickCount();

                    if (ourDesktopActive)
                    {
                        pendingHiddenMouse = false;
                        if (current.Tick != lastTick)
                        {
                            bool moved = cursorNow && cursorSeen
                                && (cursor.X != lastCursor.X || cursor.Y != lastCursor.Y);
                            if (!actionNow && moved)
                            {
                                // Pure mouse movement: stay on the animated
                                // lock screen instead of dropping to static.
                                lastTick = current.Tick;
                                if (cursorNow) { lastCursor = cursor; cursorSeen = true; }
                                return;
                            }
                            stopReason = actionNow || !moved ? "other" : "mouse";
                            stopTick = current.Tick;
                            shutdownRequested = true;
                            app.Shutdown();
                            return;
                        }
                        if (cursorNow) { lastCursor = cursor; cursorSeen = true; }
                        return;
                    }

                    // Winlogon moved away from the ScreenSaver desktop (a secure
                    // screensaver wakes on input). Input here may be a click or
                    // a key, so only treat it as pure movement after it settles
                    // and no mouse button activity is seen.
                    if (current.Tick != lastTick)
                    {
                        lastTick = current.Tick;
                        if (actionNow)
                        {
                            stopReason = "other";
                            stopTick = current.Tick;
                            shutdownRequested = true;
                            app.Shutdown();
                            return;
                        }
                        pendingHiddenMouse = true;
                        hiddenMouseSince = now;
                        hiddenMouseTick = current.Tick;
                    }
                    else if (pendingHiddenMouse && unchecked(now - hiddenMouseSince) >= 220)
                    {
                        stopReason = "mouse";
                        stopTick = hiddenMouseTick;
                        shutdownRequested = true;
                        app.Shutdown();
                    }
                };
                watcher.Start();
                try
                {
                    app.Run();
                }
                finally
                {
                    watcher.Stop();
                    try
                    {
                        File.WriteAllText(exitMarker,
                            stopReason + "|" + stopTick.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    catch (Exception) { }
                    try { File.Delete(startedMarker); } catch (Exception) { }
                    LockScreenManager.Note("screensaver exited: " + stopReason + " tick=" + stopTick);
                    foreach (var window in windows) { try { window.Close(); } catch (Exception) { } }
                    foreach (var view in views) { try { view.Dispose(); } catch (Exception) { } }
                }
            }
            catch (Exception ex)
            {
                Diag.Log("screensaver", "Run failed: " + ex);
                LockScreenManager.Note("screensaver Run failed: " + ex.Message);
            }
        }

        static string InputDesktopName()
        {
            IntPtr desktop = OpenInputDesktop(0, false, 0x0001);
            if (desktop == IntPtr.Zero) return null;
            try
            {
                var name = new StringBuilder(128);
                int needed;
                return GetUserObjectInformation(desktop, 2, name, name.Capacity * 2, out needed)
                    ? name.ToString() : null;
            }
            catch (Exception) { return null; }
            finally { CloseDesktop(desktop); }
        }

        // Mouse buttons only. Keyboard input never moves the cursor, so it is
        // already classified as a non-mouse action by the cursor position.
        static bool AnyMouseButtonActivity()
        {
            int[] buttons = { 0x01, 0x02, 0x04, 0x05, 0x06 };
            for (int i = 0; i < buttons.Length; i++)
            {
                short state = GetAsyncKeyState(buttons[i]);
                if ((state & 0x8000) != 0 || (state & 0x0001) != 0) return true;
            }
            return false;
        }

        static void Position(IntPtr handle, System.Drawing.Rectangle bounds)
        {
            SetWindowPos(handle, HwndTopmost,
                bounds.X, bounds.Y, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height),
                SwpShowWindow | SwpNoActivate | SwpFrameChanged);
        }
    }
}
