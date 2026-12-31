using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Serialization;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Luminous
{
    public sealed class LockScreenState
    {
        public bool HasOriginal;
        public string OriginalImagePath;
        public string OriginalBackupFile;
        public int OriginalSpotlightEnabled = -1;
        public int OriginalSpotlightOverlay = -1;
        public int OriginalSlideshowEnabled = -1;
        public string CurrentFile;
        public string CurrentName;
        // Windows cannot animate the native LogonUI lock-screen image. When the
        // lock-screen wallpaper is a dynamic scene we mirror it onto the lock
        // screen with a short secure screensaver that Windows itself launches
        // above LockApp. The scene is kept here so Luminous.scr (a separate
        // process) can rebuild the exact animation after a Win+L.
        public bool DynamicLockScreen;
        public Scene CurrentScene;
        public bool OriginalScreenSaverCaptured;
        public string OriginalScreenSaverPath;
        public int OriginalScreenSaveActive = -1;
        public int OriginalScreenSaveTimeOut = -1;
        public int OriginalScreenSaverIsSecure = -1;
    }

    // Independent Windows 10 / 11 lock screen wallpaper manager. Uses WinRT
    // Windows.System.UserProfile.LockScreen through reflection (matching
    // SmtcMediaReader's zero-dependency pattern), backs up the user's original
    // lock screen image & Spotlight/Slideshow state before the first change,
    // and supports all Luminous wallpaper types (built-in WebGL/2.5D, custom
    // HTML/packages, 2.5D vivified photos, videos, static photos, local images).
    sealed class LockScreenManager
    {
        // Keep every static dependency above Shared: C# runs static field
        // initializers in textual order, so Shared must be constructed only
        // after StateSerializer and the log gate exist.
        static readonly XmlSerializer StateSerializer = new XmlSerializer(typeof(LockScreenState));
        const string ContentDeliveryKey = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
        const string LockScreenRegKey = @"Software\Microsoft\Windows\CurrentVersion\Lock Screen";
        const string PersonalizationPolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\Personalization";
        const string OriginalBackupName = "original_backup.img";
        const string DesktopRegKey = @"Control Panel\Desktop";
        const string ScreensaverMarkerName = "screensaver.lock";
        const string ScreensaverStartedName = "screensaver.started";
        const string ScreensaverExitName = "screensaver.exit";
        const string DynamicLogName = "dynamic.log";
        const long MaxBackupBytes = 64L * 1024 * 1024;
        static readonly object DynamicLogGate = new object();
        public static readonly LockScreenManager Shared = new LockScreenManager();

        LockScreenState state;
        int activeToken;
        int monitorToken;
        OffscreenWebCapturer activeCapturer;

        public string Folder
        {
            get { return Path.Combine(Store.Folder, "LockScreen"); }
        }

        string StatePath
        {
            get { return Path.Combine(Folder, "state.xml"); }
        }

        public bool CanRestore
        {
            get
            {
                if (state == null || !state.HasOriginal) return false;
                if (!string.IsNullOrEmpty(state.OriginalBackupFile)
                    && File.Exists(Path.Combine(Folder, state.OriginalBackupFile))) return true;
                if (!string.IsNullOrEmpty(state.OriginalImagePath)
                    && File.Exists(state.OriginalImagePath)) return true;
                if (state.OriginalSpotlightEnabled == 1 || state.OriginalSlideshowEnabled == 1) return true;
                return false;
            }
        }

        public string CurrentName
        {
            get
            {
                if (state == null || string.IsNullOrEmpty(state.CurrentFile)) return null;
                if (!File.Exists(Path.Combine(Folder, state.CurrentFile))) return null;
                return state.CurrentName;
            }
        }

        // The animation is only enabled when the current lock-screen selection
        // is a dynamic scene and the locked-session marker still belongs to a
        // live Luminous process. Luminous.scr uses these checks so a stale
        // marker can never turn into an always-on screensaver.
        public bool IsDynamicLockScreen
        {
            get
            {
                return state != null && state.DynamicLockScreen
                    && SceneAvailable(state.CurrentScene);
            }
        }

        public Scene CurrentDynamicScene
        {
            get { return state == null || state.CurrentScene == null ? null : state.CurrentScene.Copy(); }
        }

        public string ScreensaverPath
        {
            get
            {
                string exe = Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrEmpty(exe)) return null;
                string dir = Path.GetDirectoryName(exe);
                return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "Luminous.scr");
            }
        }

        public bool IsScreensaverActive
        {
            get
            {
                if (!IsDynamicLockScreen) return false;
                string marker = Path.Combine(Folder, ScreensaverMarkerName);
                try
                {
                    if (!File.Exists(marker)) return false;
                    string[] parts = File.ReadAllText(marker).Split(new[] { '\r', '\n' },
                        StringSplitOptions.RemoveEmptyEntries);
                    int pid;
                    if (parts.Length == 0 || !int.TryParse(parts[0].Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out pid) || pid <= 0) return false;
                    if (pid == Process.GetCurrentProcess().Id) return false;
                    using (var process = Process.GetProcessById(pid))
                    {
                        if (process.HasExited) return false;
                        string expected = parts.Length > 1 ? parts[1].Trim() : "Luminous";
                        return string.Equals(process.ProcessName, expected, StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch (Exception) { return false; }
            }
        }

        public bool HasPendingScreenSaverRestore
        {
            get { return state != null && state.OriginalScreenSaverCaptured; }
        }

        // Always-on, tiny lifecycle log for the dynamic lock screen. The
        // screensaver process is started by Windows, so relying on an
        // environment-gated diagnostic would hide exactly the events needed
        // to tell why a lock screen stayed static.
        public static void Note(string message)
        {
            try
            {
                string folder = Path.Combine(Store.Folder, "LockScreen");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, DynamicLogName);
                lock (DynamicLogGate)
                {
                    try
                    {
                        if (File.Exists(path) && new FileInfo(path).Length > 128 * 1024) File.Delete(path);
                    }
                    catch (Exception) { }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                        + " [" + Process.GetCurrentProcess().Id + "] " + message + Environment.NewLine);
                }
            }
            catch (Exception) { }
        }

        static bool SceneAvailable(Scene scene)
        {
            if (scene == null || !scene.IsValid()) return false;
            if (Images.Builtins.Exists(item => item.FileName == scene.FileName)) return true;
            try
            {
                if (scene.Package)
                {
                    string id = scene.FileName.Substring(0, scene.FileName.IndexOf('/'));
                    return File.Exists(Path.Combine(Store.Folder, id, "index.html"));
                }
                return File.Exists(Path.Combine(Store.Folder, scene.FileName));
            }
            catch (Exception) { return false; }
        }

        LockScreenManager()
        {
            state = ReadState();
        }

        LockScreenState ReadState()
        {
            try
            {
                if (!File.Exists(StatePath)) return new LockScreenState();
                using (var reader = XmlReader.Create(StatePath, new XmlReaderSettings { XmlResolver = null }))
                {
                    var decoded = StateSerializer.Deserialize(reader) as LockScreenState;
                    return decoded ?? new LockScreenState();
                }
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "ReadState failed: " + ex.Message);
                Note("ReadState failed: " + ex);
                return new LockScreenState();
            }
        }

        void SaveState()
        {
            Directory.CreateDirectory(Folder);
            string tmp = StatePath + ".tmp";
            using (var stream = File.Create(tmp))
                StateSerializer.Serialize(stream, state);
            if (File.Exists(StatePath)) File.Replace(tmp, StatePath, null);
            else File.Move(tmp, StatePath);
        }

        public void CancelActive()
        {
            activeToken++;
            if (activeCapturer != null)
            {
                activeCapturer.Cancel();
                activeCapturer = null;
            }
        }

        static void GetPrimaryTarget(out int width, out int height, out double dpiScale)
        {
            width = 2560;
            height = 1440;
            dpiScale = 1.5;
            try
            {
                var screens = Forms.Screen.AllScreens;
                long bestArea = 0;
                Forms.Screen bestScreen = null;
                for (int i = 0; i < screens.Length; i++)
                {
                    var b = screens[i].Bounds;
                    long area = (long)Math.Max(1, b.Width) * Math.Max(1, b.Height);
                    if (area > bestArea)
                    {
                        bestArea = area;
                        bestScreen = screens[i];
                    }
                }
                if (bestScreen != null)
                {
                    width = Math.Max(640, Math.Min(3840, bestScreen.Bounds.Width));
                    height = Math.Max(480, Math.Min(2160, bestScreen.Bounds.Height));
                    dpiScale = QueryMonitorScale(bestScreen);
                }
            }
            catch (Exception) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WinPoint { public int X, Y; }

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(WinPoint pt, uint flags);
        [DllImport("shcore.dll")]
        static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        static double QueryMonitorScale(Forms.Screen screen)
        {
            try
            {
                var pt = new WinPoint {
                    X = screen.Bounds.Left + screen.Bounds.Width / 2,
                    Y = screen.Bounds.Top + screen.Bounds.Height / 2
                };
                IntPtr mon = MonitorFromPoint(pt, 2);
                if (mon != IntPtr.Zero)
                {
                    uint dx, dy;
                    if (GetDpiForMonitor(mon, 0, out dx, out dy) == 0 && dx >= 96)
                        return Math.Max(1.0, Math.Min(3.0, dx / 96.0));
                }
            }
            catch (Exception) { }
            return 1.0;
        }

        public async Task<string> ApplyImageFileAsync(string sourcePath, string displayName)
        {
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
                throw new FileNotFoundException("找不到所选图片文件。", sourcePath);

            int token = ++activeToken;
            if (activeCapturer != null)
            {
                activeCapturer.Cancel();
                activeCapturer = null;
            }

            string label = string.IsNullOrEmpty(displayName)
                ? Path.GetFileNameWithoutExtension(sourcePath)
                : displayName;

            BitmapSource loaded = await Task.Run(() => LoadImageWithOrientation(sourcePath, 5120));
            if (token != activeToken) return null;
            if (loaded == null)
                throw new InvalidDataException("无法读取所选图片文件，请选择 PNG / JPG / BMP / TIFF / WebP 图片。");

            BitmapSource flat = FlattenOpaque(loaded) ?? loaded;
            await ApplyBitmapInternalAsync(flat, label, token, null);
            return token == activeToken ? label : null;
        }

        public async Task<string> ApplySceneAsync(Scene scene, Wallpaper liveWallpaper, Wallpaper previewWallpaper)
        {
            if (scene == null) throw new ArgumentNullException("scene");
            int token = ++activeToken;
            if (activeCapturer != null)
            {
                activeCapturer.Cancel();
                activeCapturer = null;
            }

            string displayName = string.IsNullOrEmpty(scene.Name) ? "Luminous 壁纸" : scene.Name;
            int targetW, targetH;
            double dpiScale;
            GetPrimaryTarget(out targetW, out targetH, out dpiScale);

            // 1. Static photo scene: render full-resolution image with point lights & brightness.
            if (!scene.Dynamic)
            {
                BitmapSource raw = await Task.Run(() => {
                    try { return scene.Picture(5120); }
                    catch (Exception) { return null; }
                });
                if (token != activeToken) return null;
                if (raw == null)
                    throw new InvalidDataException("无法读取静态壁纸原图，请确认文件存在且未损坏。");

                BitmapSource composed = ComposeSceneImage(raw, scene, targetW, targetH, false) ?? raw;
                await ApplyBitmapInternalAsync(composed, displayName, token, null);
                return token == activeToken ? displayName : null;
            }

            // 2. Dynamic scenes (built-in 12 WebGL/2.5D, custom HTML, package, 2.5D photo, video):
            double? seekSeconds = null;
            if (scene.Video)
            {
                LocalPage livePage = liveWallpaper != null ? liveWallpaper.Page : null;
                LocalPage prevPage = previewWallpaper != null ? previewWallpaper.Page : null;
                if (livePage != null && livePage.IsReadyForSnapshot)
                    seekSeconds = await livePage.QueryVideoCurrentTimeAsync();
                if (!seekSeconds.HasValue && prevPage != null && prevPage.IsReadyForSnapshot)
                    seekSeconds = await prevPage.QueryVideoCurrentTimeAsync();
                if (!seekSeconds.HasValue) seekSeconds = 0.5;
                if (token != activeToken) return null;
            }

            // Try clean offscreen full-resolution render first (strips clock & music overlays).
            BitmapSource captured = null;
            var capturer = new OffscreenWebCapturer(scene, targetW, targetH, dpiScale, seekSeconds);
            activeCapturer = capturer;
            try
            {
                captured = await capturer.CaptureAsync();
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "OffscreenWebCapturer error: " + ex.Message);
            }
            finally
            {
                if (ReferenceEquals(activeCapturer, capturer)) activeCapturer = null;
            }
            if (token != activeToken) return null;

            bool applyVideoFilters = false;
            BitmapSource chosen = (captured != null && IsNonBlankImage(captured)) ? captured : null;

            // Fallback 1: snapshot active full-screen desktop or live editor preview WebView2.
            if (chosen == null)
            {
                LocalPage fallbackPage = null;
                if (liveWallpaper != null && liveWallpaper.Page != null && liveWallpaper.Page.IsReadyForSnapshot)
                    fallbackPage = liveWallpaper.Page;
                else if (previewWallpaper != null && previewWallpaper.Page != null && previewWallpaper.Page.IsReadyForSnapshot)
                    fallbackPage = previewWallpaper.Page;

                if (fallbackPage != null)
                {
                    BitmapSource liveSnap = await fallbackPage.CaptureSnapshotAsync(true);
                    if (token != activeToken) return null;
                    if (liveSnap != null && IsNonBlankImage(liveSnap))
                        chosen = liveSnap;
                }
            }

            // Fallback 2 (Video): native shell high-res video frame extractor.
            if (chosen == null && scene.Video && Store.IsLocal(scene.FileName))
            {
                string fullVideo = Path.Combine(Store.Folder, scene.FileName);
                BitmapSource frame = await Task.Run(() => VideoThumbnails.ExtractFrame(fullVideo, targetW, targetH));
                if (token != activeToken) return null;
                if (frame != null && IsNonBlankImage(frame))
                {
                    chosen = frame;
                    applyVideoFilters = true;
                }
            }

            // Fallback 3: scene cover / preview artwork.
            if (chosen == null)
            {
                BitmapSource pic = await Task.Run(() => {
                    try { return scene.Picture(3840); }
                    catch (Exception) { return null; }
                });
                if (token != activeToken) return null;
                if (pic != null)
                {
                    chosen = pic;
                    applyVideoFilters = scene.Video;
                }
            }

            if (chosen == null)
                throw new InvalidOperationException("未能截取到有效的动态壁纸画面，请等待壁纸加载完成后重试。");

            int outW = chosen.PixelWidth > 0 ? chosen.PixelWidth : targetW;
            int outH = chosen.PixelHeight > 0 ? chosen.PixelHeight : targetH;
            BitmapSource finalImg = ComposeSceneImage(chosen, scene, outW, outH, applyVideoFilters) ?? chosen;
            await ApplyBitmapInternalAsync(finalImg, displayName, token, scene.Dynamic ? scene : null);
            return token == activeToken ? displayName : null;
        }

        async Task ApplyBitmapInternalAsync(BitmapSource image, string displayName, int token, Scene dynamicScene)
        {
            if (image == null) throw new ArgumentNullException("image");
            if (image.CanFreeze && !image.IsFrozen) image.Freeze();

            // A dynamic lock screen is played by Luminous.scr above the native
            // lock screen. Make sure that companion executable is in place
            // before the first Win+L, otherwise the native image would stay
            // static after the scene was accepted.
            if (dynamicScene != null && EnsureScreensaverFile() == null)
                throw new InvalidOperationException("无法准备动态锁屏组件（Luminous.scr）。请确认安装目录可写后重试。");

            await Task.Run(() => {
                if (token != activeToken) return;
                EnsureNotBlockedByPolicy();
                CaptureOriginalIfNeeded();
                Directory.CreateDirectory(Folder);

                string fileName = "lock_" + Guid.NewGuid().ToString("N") + ".png";
                string destPath = Path.Combine(Folder, fileName);
                byte[] pngBytes = EncodePng(image);
                File.WriteAllBytes(destPath, pngBytes);

                try
                {
                    DisableConflictingModes();
                    try
                    {
                        WinRtLockScreen.SetImage(destPath, pngBytes);
                    }
                    catch (Exception pngEx)
                    {
                        // Defensive retry with high-quality JPEG if system rejects a large PNG stream.
                        Diag.Log("lockscreen", "PNG set failed, retrying JPEG: " + pngEx.Message);
                        byte[] jpgBytes = EncodeJpeg(image, 95);
                        string jpgName = "lock_" + Guid.NewGuid().ToString("N") + ".jpg";
                        string jpgPath = Path.Combine(Folder, jpgName);
                        File.WriteAllBytes(jpgPath, jpgBytes);
                        try
                        {
                            WinRtLockScreen.SetImage(jpgPath, jpgBytes);
                            try { File.Delete(destPath); } catch (Exception) { }
                            fileName = jpgName;
                            destPath = jpgPath;
                        }
                        catch
                        {
                            try { File.Delete(jpgPath); } catch (Exception) { }
                            throw;
                        }
                    }
                }
                catch
                {
                    try { if (File.Exists(destPath)) File.Delete(destPath); } catch (Exception) { }
                    throw;
                }

                state.CurrentFile = fileName;
                state.CurrentName = displayName;
                state.DynamicLockScreen = dynamicScene != null;
                state.CurrentScene = dynamicScene == null ? null : dynamicScene.Copy();
                SaveState();
                CleanupOldLockFiles(fileName);
            });

            // Switching back to a static lock screen (or a local image) should
            // release any secure screensaver we registered earlier. Applying a
            // dynamic scene happens while the editor is visible, so the lock
            // screen is not active here and the registration will be created
            // again by OnSessionLocked().
            if (dynamicScene == null) RestoreOriginalScreenSaver();
        }

        public async Task RestoreOriginalAsync()
        {
            CancelActive();
            if (!CanRestore)
                throw new InvalidOperationException("当前没有可还原的系统原始锁屏记录。");

            await Task.Run(() => {
                EnsureNotBlockedByPolicy();

                bool restoredImage = false;
                Exception lastErr = null;

                // 1. Prefer original file path if it still exists on disk.
                if (!string.IsNullOrEmpty(state.OriginalImagePath) && File.Exists(state.OriginalImagePath))
                {
                    try
                    {
                        byte[] raw = File.ReadAllBytes(state.OriginalImagePath);
                        WinRtLockScreen.SetImage(state.OriginalImagePath, raw);
                        restoredImage = true;
                    }
                    catch (Exception ex) { lastErr = ex; }
                }

                // 2. Fallback to the exact byte snapshot captured from LockScreen.GetImageStream().
                if (!restoredImage && !string.IsNullOrEmpty(state.OriginalBackupFile))
                {
                    string backupPath = Path.Combine(Folder, state.OriginalBackupFile);
                    if (File.Exists(backupPath))
                    {
                        try
                        {
                            byte[] raw = File.ReadAllBytes(backupPath);
                            WinRtLockScreen.SetImage(backupPath, raw);
                            restoredImage = true;
                        }
                        catch (Exception ex) { lastErr = ex; }
                    }
                }

                // 3. Restore Windows Spotlight or Slideshow if originally enabled.
                bool restoredMode = false;
                if (state.OriginalSpotlightEnabled == 1)
                {
                    if (WriteDword(ContentDeliveryKey, "RotatingLockScreenEnabled", 1))
                        restoredMode = true;
                    if (state.OriginalSpotlightOverlay >= 0)
                        WriteDword(ContentDeliveryKey, "RotatingLockScreenOverlayEnabled", state.OriginalSpotlightOverlay);
                }
                if (state.OriginalSlideshowEnabled == 1)
                {
                    if (WriteDword(LockScreenRegKey, "SlideshowEnabled", 1))
                        restoredMode = true;
                }

                if (!restoredImage && !restoredMode)
                {
                    if (lastErr != null) throw lastErr;
                    throw new InvalidOperationException("原始系统锁屏文件已不存在，请在「Windows 设置 → 个性化 → 锁屏界面」中重新选择。");
                }

                RestoreOriginalScreenSaver();
                state = new LockScreenState();
                SaveState();
                CleanupOldLockFiles(null);
                try
                {
                    string backupPath = Path.Combine(Folder, OriginalBackupName);
                    if (File.Exists(backupPath)) File.Delete(backupPath);
                }
                catch (Exception) { }
            });
        }

        // Creates/refreshes the Luminous.scr companion next to Luminous.exe.
        // The screensaver has to sit beside the WebView2 assemblies, so the
        // user-writable installation directory is the right home for it.
        public string EnsureScreensaverFile()
        {
            try
            {
                string exe = Assembly.GetExecutingAssembly().Location;
                string dest = ScreensaverPath;
                if (string.IsNullOrEmpty(exe) || string.IsNullOrEmpty(dest) || !File.Exists(exe)) return null;
                string fullExe = Path.GetFullPath(exe);
                string fullDest = Path.GetFullPath(dest);
                if (string.Equals(fullExe, fullDest, StringComparison.OrdinalIgnoreCase))
                    return File.Exists(fullDest) ? fullDest : null;

                var source = new FileInfo(fullExe);
                var target = new FileInfo(fullDest);
                if (!target.Exists || target.Length != source.Length
                    || target.LastWriteTimeUtc < source.LastWriteTimeUtc)
                {
                    string dir = Path.GetDirectoryName(fullDest);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string tmp = fullDest + ".tmp";
                    File.Copy(fullExe, tmp, true);
                    if (File.Exists(fullDest)) File.Replace(tmp, fullDest, null);
                    else File.Move(tmp, fullDest);
                }
                return File.Exists(fullDest) ? fullDest : null;
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "EnsureScreensaverFile failed: " + ex.Message);
                return null;
            }
        }

        // Luminous.scr is launched by Windows after Win+L once the user session
        // is locked. Registering it only for the locked interval keeps the
        // user's own screensaver intact while the desktop is in use.
        public void OnSessionLocked()
        {
            try
            {
                Note("session locked: dynamic=" + IsDynamicLockScreen);
                if (!IsDynamicLockScreen) return;
                string scr = EnsureScreensaverFile();
                if (string.IsNullOrEmpty(scr))
                {
                    Diag.Log("lockscreen", "Dynamic lock screen skipped: Luminous.scr is unavailable.");
                    Note("skipped: Luminous.scr is unavailable");
                    return;
                }

                if (!state.OriginalScreenSaverCaptured)
                {
                    state.OriginalScreenSaverPath = ReadRegistryString(DesktopRegKey, "SCRNSAVE.EXE");
                    state.OriginalScreenSaveActive = ReadRegistryStringInt(DesktopRegKey, "ScreenSaveActive", -1);
                    state.OriginalScreenSaveTimeOut = ReadRegistryStringInt(DesktopRegKey, "ScreenSaveTimeOut", -1);
                    state.OriginalScreenSaverIsSecure = ReadRegistryStringInt(DesktopRegKey, "ScreenSaverIsSecure", -1);
                    state.OriginalScreenSaverCaptured = true;
                    SaveState();
                }

                Directory.CreateDirectory(Folder);
                try
                {
                    string started = Path.Combine(Folder, ScreensaverStartedName);
                    if (File.Exists(started)) File.Delete(started);
                    string exit = Path.Combine(Folder, ScreensaverExitName);
                    if (File.Exists(exit)) File.Delete(exit);
                }
                catch (Exception) { }
                string marker = Path.Combine(Folder, ScreensaverMarkerName);
                string tmp = marker + ".tmp";
                var current = Process.GetCurrentProcess();
                File.WriteAllText(tmp, current.Id.ToString(CultureInfo.InvariantCulture)
                    + "\n" + current.ProcessName);
                if (File.Exists(marker)) File.Replace(tmp, marker, null);
                else File.Move(tmp, marker);

                WriteRegistryString(DesktopRegKey, "SCRNSAVE.EXE", scr);
                WriteRegistryString(DesktopRegKey, "ScreenSaverIsSecure", "1");
                WriteRegistryString(DesktopRegKey, "ScreenSaveActive", "1");
                // Keep the user's original ScreenSaveTimeOut. We force the
                // screensaver immediately below, so there is no need to turn
                // the lock screen into a 2-second idle timer (which would keep
                // re-covering the sign-in prompt after every key press).
                NotifyDesktopSettingsChanged();
                Note("armed: scr=" + scr + " originalCaptured=" + state.OriginalScreenSaverCaptured);
                StartLockMonitor();
                Diag.Log("lockscreen", "Dynamic lock screen armed: " + scr);
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "OnSessionLocked failed: " + ex.Message);
                Note("OnSessionLocked failed: " + ex.Message);
                try { RestoreOriginalScreenSaver(); } catch (Exception) { }
            }
        }

        public void OnSessionUnlocked()
        {
            RestoreOriginalScreenSaver();
        }

        // Restores the exact screensaver configuration captured before the
        // first dynamic lock screen, and removes the locked-session marker so
        // any Luminous.scr instance exits immediately.
        public void RestoreOriginalScreenSaver()
        {
            try
            {
                Interlocked.Increment(ref monitorToken);
                string marker = Path.Combine(Folder, ScreensaverMarkerName);
                if (File.Exists(marker))
                {
                    try { File.Delete(marker); } catch (Exception) { }
                }
                string started = Path.Combine(Folder, ScreensaverStartedName);
                if (File.Exists(started))
                {
                    try { File.Delete(started); } catch (Exception) { }
                }
                string exit = Path.Combine(Folder, ScreensaverExitName);
                if (File.Exists(exit))
                {
                    try { File.Delete(exit); } catch (Exception) { }
                }
                if (state == null || !state.OriginalScreenSaverCaptured) return;

                RestoreRegistryString(DesktopRegKey, "SCRNSAVE.EXE", state.OriginalScreenSaverPath);
                RestoreRegistryIntString(DesktopRegKey, "ScreenSaveActive", state.OriginalScreenSaveActive);
                RestoreRegistryIntString(DesktopRegKey, "ScreenSaveTimeOut", state.OriginalScreenSaveTimeOut);
                RestoreRegistryIntString(DesktopRegKey, "ScreenSaverIsSecure", state.OriginalScreenSaverIsSecure);
                NotifyDesktopSettingsChanged();

                state.OriginalScreenSaverCaptured = false;
                state.OriginalScreenSaverPath = null;
                state.OriginalScreenSaveActive = -1;
                state.OriginalScreenSaveTimeOut = -1;
                state.OriginalScreenSaverIsSecure = -1;
                SaveState();
                Diag.Log("lockscreen", "Original screensaver settings restored.");
                Note("original screensaver settings restored");
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "RestoreOriginalScreenSaver failed: " + ex.Message);
            }
        }

        static string ReadRegistryString(string subKey, string valueName)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(subKey, false))
                {
                    if (key == null) return null;
                    object value = key.GetValue(valueName);
                    return value == null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
                }
            }
            catch (Exception) { return null; }
        }

        static int ReadRegistryStringInt(string subKey, string valueName, int fallback)
        {
            string raw = ReadRegistryString(subKey, valueName);
            int value;
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        static bool WriteRegistryString(string subKey, string valueName, string value)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(subKey))
                {
                    if (key == null) return false;
                    key.SetValue(valueName, value, RegistryValueKind.String);
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        static void DeleteRegistryValue(string subKey, string valueName)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(subKey, true))
                {
                    if (key != null) key.DeleteValue(valueName, false);
                }
            }
            catch (Exception) { }
        }

        static void RestoreRegistryString(string subKey, string valueName, string original)
        {
            if (original == null) DeleteRegistryValue(subKey, valueName);
            else WriteRegistryString(subKey, valueName, original);
        }

        static void RestoreRegistryIntString(string subKey, string valueName, int original)
        {
            if (original < 0) DeleteRegistryValue(subKey, valueName);
            else WriteRegistryString(subKey, valueName, original.ToString(CultureInfo.InvariantCulture));
        }

        [StructLayout(LayoutKind.Sequential)]
        struct LastInputInfo
        {
            public uint Size;
            public uint Tick;
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetShellWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string className, string windowTitle);
        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam,
            IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SendNotifyMessage(IntPtr window, uint message, IntPtr wParam, string lParam);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SendNotifyMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LastInputInfo info);
        [DllImport("kernel32.dll")]
        static extern uint GetTickCount();

        const uint WmSysCommand = 0x0112;
        const uint ScScreenSave = 0xF140;
        const uint WmSettingChange = 0x001A;
        const uint SmtoAbortIfHung = 0x0002;
        static readonly IntPtr HwndBroadcast = new IntPtr(0xffff);

        static void NotifyDesktopSettingsChanged()
        {
            try
            {
                SendNotifyMessage(HwndBroadcast, WmSettingChange, IntPtr.Zero, "Control Panel\\Desktop");
            }
            catch (Exception) { }
        }

        static uint LastInputTick()
        {
            try
            {
                var info = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
                return GetLastInputInfo(ref info) ? info.Tick : 0u;
            }
            catch (Exception) { return 0u; }
        }

        // Windows does not reliably honor the idle screensaver timer while the
        // LockApp lock screen is up. Send SC_SCREENSAVE to the shell directly,
        // exactly like ZoomIt's secure break timer: it starts Luminous.scr on
        // the ScreenSaver desktop, above the lock screen.
        static bool TriggerScreenSaver()
        {
            try
            {
                IntPtr shell = GetShellWindow();
                if (shell == IntPtr.Zero) shell = FindWindow("Progman", null);
                if (shell == IntPtr.Zero)
                {
                    Note("trigger failed: Progman not found");
                    return false;
                }
                IntPtr result;
                IntPtr sent = SendMessageTimeout(shell, WmSysCommand, new IntPtr(ScScreenSave),
                    IntPtr.Zero, SmtoAbortIfHung, 2500, out result);
                Note("SC_SCREENSAVE -> 0x" + shell.ToInt64().ToString("X") + " ok=" + (sent != IntPtr.Zero)
                    + " result=" + result.ToInt64() + " err=" + Marshal.GetLastWin32Error());
                if (sent == IntPtr.Zero)
                {
                    SendNotifyMessage(HwndBroadcast, WmSysCommand, new IntPtr(ScScreenSave), IntPtr.Zero);
                    Note("SC_SCREENSAVE broadcast fallback sent");
                }
                return sent != IntPtr.Zero;
            }
            catch (Exception ex)
            {
                Note("trigger failed: " + ex.Message);
                return false;
            }
        }

        static bool StartedProcessAlive(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                string[] parts = File.ReadAllText(path).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                int pid;
                if (parts.Length == 0 || !int.TryParse(parts[0].Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out pid) || pid <= 0) return false;
                if (pid == Process.GetCurrentProcess().Id) return false;
                using (var process = Process.GetProcessById(pid))
                {
                    if (process.HasExited) return false;
                    string expected = parts.Length > 1 ? parts[1].Trim() : "Luminous";
                    return string.Equals(process.ProcessName, expected, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception) { return false; }
        }

        static uint IdleMilliseconds()
        {
            uint last = LastInputTick();
            if (last == 0) return 0;
            return unchecked(GetTickCount() - last);
        }

        static bool HasLogonUi()
        {
            try { return Process.GetProcessesByName("LogonUI").Length > 0; }
            catch (Exception) { return false; }
        }

        // Keeps the dynamic lock screen armed for the whole locked interval:
        // the initial trigger runs after the lock transition settles, and a
        // mouse-only dismissal is followed by one automatic re-trigger once
        // the pointer stops. Clicks and keys never auto-resume, so the sign-in
        // prompt is not covered.
        void StartLockMonitor()
        {
            try
            {
                int token = Interlocked.Increment(ref monitorToken);
                string marker = Path.Combine(Folder, ScreensaverMarkerName);
                string started = Path.Combine(Folder, ScreensaverStartedName);
                string exit = Path.Combine(Folder, ScreensaverExitName);
                uint lockTick = GetTickCount();
                bool logonUiAtLock = HasLogonUi();
                Note("lock monitor started: logonUI=" + logonUiAtLock);
                Task.Run(async () => {
                    string lastPhase = null;
                    uint lastTrigger = 0;
                    uint initialInput = 0;
                    bool initialSent = false;
                    int initialAttempts = 0;
                    uint handledExitTick = 0;
                    bool extraInputAfterMouseExit = false;
                    try
                    {
                        while (Volatile.Read(ref monitorToken) == token && File.Exists(marker))
                        {
                            uint now = GetTickCount();
                            bool running = StartedProcessAlive(started);
                            if (!running && File.Exists(started))
                            {
                                try { File.Delete(started); } catch (Exception) { }
                            }
                            if (running)
                            {
                                if (lastPhase != "saver")
                                {
                                    Note("lock monitor phase=saver");
                                    lastPhase = "saver";
                                }
                                await Task.Delay(140);
                                continue;
                            }

                            string exitInfo = null;
                            try { if (File.Exists(exit)) exitInfo = File.ReadAllText(exit).Trim(); }
                            catch (Exception) { }
                            string exitReason = null;
                            uint exitTick = 0;
                            if (!string.IsNullOrEmpty(exitInfo))
                            {
                                string[] parts = exitInfo.Split('|');
                                exitReason = parts[0];
                                if (parts.Length > 1)
                                    uint.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out exitTick);
                            }
                            if (exitTick != handledExitTick)
                            {
                                handledExitTick = exitTick;
                                extraInputAfterMouseExit = false;
                                Note("screensaver exit observed: reason=" + (exitReason ?? "none") + " tick=" + exitTick);
                            }

                            uint lastTick = LastInputTick();
                            uint idle = IdleMilliseconds();
                            bool cooled = lastTrigger == 0 || unchecked(now - lastTrigger) >= 900;
                            bool signInVisible = false;
                            if (exitReason == "mouse")
                            {
                                if (exitTick != 0 && lastTick != exitTick)
                                {
                                    if (!extraInputAfterMouseExit)
                                        Note("auto-resume suppressed: additional input after mouse dismissal");
                                    extraInputAfterMouseExit = true;
                                }
                                if (!extraInputAfterMouseExit && !logonUiAtLock && HasLogonUi())
                                    signInVisible = true;
                            }

                            string phase = exitReason == null ? "waiting"
                                : exitReason == "mouse" ? (signInVisible ? "mouse/signin"
                                    : extraInputAfterMouseExit ? "mouse/suppressed" : "mouse/pending")
                                : "other";
                            if (phase != lastPhase)
                            {
                                Note("lock monitor phase=" + phase);
                                lastPhase = phase;
                            }

                            bool canTrigger = false;
                            if (!initialSent)
                            {
                                canTrigger = unchecked(now - lockTick) >= 550;
                            }
                            else if (exitReason == "mouse")
                            {
                                if (!signInVisible && !extraInputAfterMouseExit && idle >= 1000 && cooled)
                                    canTrigger = true;
                            }
                            else if (exitReason == null && initialAttempts < 2)
                            {
                                canTrigger = cooled && lastTick == initialInput
                                    && unchecked(now - lastTrigger) >= 1500;
                            }

                            if (canTrigger)
                            {
                                Note("triggering screensaver: initial=" + !initialSent + " reason="
                                    + (exitReason ?? "none") + " idle=" + idle + "ms logonUI=" + HasLogonUi());
                                TriggerScreenSaver();
                                lastTrigger = GetTickCount();
                                if (!initialSent)
                                {
                                    initialSent = true;
                                    initialAttempts = 1;
                                    initialInput = LastInputTick();
                                }
                                else initialAttempts++;
                                await Task.Delay(450);
                                continue;
                            }
                            await Task.Delay(150);
                        }
                        Note("lock monitor stopped");
                    }
                    catch (Exception ex)
                    {
                        Note("lock monitor failed: " + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                Note("lock monitor scheduling failed: " + ex.Message);
            }
        }

        void CaptureOriginalIfNeeded()
        {
            if (state.HasOriginal) return;

            string lockPrefix = Path.GetFullPath(Folder);
            if (!lockPrefix.EndsWith("\\", StringComparison.Ordinal)) lockPrefix += "\\";

            state.OriginalSpotlightEnabled = ReadDword(ContentDeliveryKey, "RotatingLockScreenEnabled", -1);
            state.OriginalSpotlightOverlay = ReadDword(ContentDeliveryKey, "RotatingLockScreenOverlayEnabled", -1);
            state.OriginalSlideshowEnabled = ReadDword(LockScreenRegKey, "SlideshowEnabled", -1);

            string origPath = WinRtLockScreen.TryGetOriginalImagePath();
            if (!string.IsNullOrEmpty(origPath))
            {
                try
                {
                    string full = Path.GetFullPath(origPath);
                    if (!full.StartsWith(lockPrefix, StringComparison.OrdinalIgnoreCase))
                        state.OriginalImagePath = full;
                }
                catch (Exception) { }
            }

            byte[] backupBytes = WinRtLockScreen.TryReadCurrentImageBytes(MaxBackupBytes);
            if (backupBytes != null && backupBytes.Length > 0)
            {
                try
                {
                    Directory.CreateDirectory(Folder);
                    string backupPath = Path.Combine(Folder, OriginalBackupName);
                    string tmp = backupPath + ".tmp";
                    File.WriteAllBytes(tmp, backupBytes);
                    if (File.Exists(backupPath)) File.Replace(tmp, backupPath, null);
                    else File.Move(tmp, backupPath);
                    state.OriginalBackupFile = OriginalBackupName;
                }
                catch (Exception ex) { Diag.Log("lockscreen", "Save backup image failed: " + ex.Message); }
            }

            state.HasOriginal = !string.IsNullOrEmpty(state.OriginalImagePath)
                || !string.IsNullOrEmpty(state.OriginalBackupFile)
                || state.OriginalSpotlightEnabled == 1
                || state.OriginalSlideshowEnabled == 1;
            if (state.HasOriginal)
                SaveState();
        }

        void DisableConflictingModes()
        {
            if (ReadDword(ContentDeliveryKey, "RotatingLockScreenEnabled", 0) == 1)
                WriteDword(ContentDeliveryKey, "RotatingLockScreenEnabled", 0);
            if (ReadDword(LockScreenRegKey, "SlideshowEnabled", 0) == 1)
                WriteDword(LockScreenRegKey, "SlideshowEnabled", 0);
        }

        static void EnsureNotBlockedByPolicy()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(PersonalizationPolicyKey, false))
                {
                    if (key == null) return;
                    object noChange = key.GetValue("NoChangingLockScreen");
                    if (noChange != null && Convert.ToInt32(noChange, CultureInfo.InvariantCulture) != 0)
                        throw new UnauthorizedAccessException("当前系统已被组策略禁止更改锁屏壁纸，请在组策略中解除限制后重试。");
                    string forced = key.GetValue("LockScreenImage") as string;
                    if (!string.IsNullOrWhiteSpace(forced))
                        throw new UnauthorizedAccessException("当前系统已由管理员策略固定锁屏图片，无法通过应用修改。");
                }
            }
            catch (UnauthorizedAccessException) { throw; }
            catch (Exception) { }
        }

        static int ReadDword(string subKey, string valueName, int fallback)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(subKey, false))
                {
                    if (key == null) return fallback;
                    object val = key.GetValue(valueName);
                    return val == null ? fallback : Convert.ToInt32(val, CultureInfo.InvariantCulture);
                }
            }
            catch (Exception) { return fallback; }
        }

        static bool WriteDword(string subKey, string valueName, int value)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(subKey))
                {
                    if (key == null) return false;
                    key.SetValue(valueName, value, RegistryValueKind.DWord);
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        void CleanupOldLockFiles(string keeping)
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (string path in Directory.GetFiles(Folder))
                {
                    string name = Path.GetFileName(path);
                    if (name == null) continue;
                    bool isLock = name.StartsWith("lock_", StringComparison.OrdinalIgnoreCase)
                        && (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                            || name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));
                    if (isLock && !string.Equals(name, keeping, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(path); } catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
        }

        static BitmapSource LoadImageWithOrientation(string sourcePath, int maxSize)
        {
            try
            {
                int orientation = 1;
                using (var stream = File.OpenRead(sourcePath))
                {
                    orientation = Images.ReadOrientation(stream);
                    if (orientation == 1) orientation = Images.ReadWicOrientation(stream);
                }
                BitmapSource decoded;
                using (var stream = File.OpenRead(sourcePath))
                    decoded = Images.Decode(stream, maxSize);
                return Images.Rotate(decoded, orientation);
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "LoadImageWithOrientation failed: " + ex.Message);
                return null;
            }
        }

        static byte[] EncodePng(BitmapSource bitmap)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        static byte[] EncodeJpeg(BitmapSource bitmap, int quality)
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        static BitmapSource FlattenOpaque(BitmapSource image)
        {
            if (image == null || image.PixelWidth <= 0 || image.PixelHeight <= 0) return null;
            int w = image.PixelWidth;
            int h = image.PixelHeight;
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
                dc.DrawImage(image, new Rect(0, 0, w, h));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        static BitmapSource ComposeSceneImage(BitmapSource baseImage, Scene scene, int targetW, int targetH, bool applyVideoFilters)
        {
            if (baseImage == null || baseImage.PixelWidth <= 0 || baseImage.PixelHeight <= 0) return null;

            bool needsLight = scene.Points != null && scene.Points.Count > 0;
            bool needsShade = scene.Light < 100;
            int mood = 0;
            int vignette = 0;
            if (applyVideoFilters)
            {
                int.TryParse(scene.GetProp("_mood", "0"), out mood);
                int.TryParse(scene.GetProp("_vignette", "0"), out vignette);
            }
            bool needsMood = applyVideoFilters && mood > 0 && mood <= 4;
            bool needsVig = applyVideoFilters && vignette > 0;

            int outW, outH;
            if (scene.Dynamic)
            {
                outW = Math.Max(1, baseImage.PixelWidth);
                outH = Math.Max(1, baseImage.PixelHeight);
            }
            else
            {
                double aspect = Math.Max(1, targetH) / (double)Math.Max(1, targetW);
                outW = Math.Max(1, Math.Min(5120, Math.Max(baseImage.PixelWidth, targetW)));
                outH = Math.Max(1, Math.Min(5120, (int)Math.Round(outW * aspect)));
            }

            if (!needsLight && !needsShade && !needsMood && !needsVig
                && baseImage.PixelWidth == outW && baseImage.PixelHeight == outH)
            {
                return FlattenOpaque(baseImage) ?? baseImage;
            }

            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            using (var dc = dv.RenderOpen())
            {
                var canvasRect = new Rect(0, 0, outW, outH);
                dc.DrawRectangle(Brushes.Black, null, canvasRect);

                // Aspect-fill base image centered inside output canvas.
                double srcAspect = baseImage.PixelWidth / (double)Math.Max(1, baseImage.PixelHeight);
                double dstAspect = outW / (double)Math.Max(1, outH);
                Rect drawRect = canvasRect;
                if (srcAspect > dstAspect)
                {
                    double scaledW = outH * srcAspect;
                    drawRect = new Rect((outW - scaledW) * 0.5, 0, scaledW, outH);
                }
                else if (srcAspect < dstAspect)
                {
                    double scaledH = outW / srcAspect;
                    drawRect = new Rect(0, (outH - scaledH) * 0.5, outW, scaledH);
                }
                dc.PushClip(new RectangleGeometry(canvasRect));
                dc.DrawImage(baseImage, drawRect);
                dc.Pop();

                if (needsMood)
                {
                    Color tint = Colors.Transparent;
                    if (mood == 1) tint = Color.FromArgb(41, 255, 184, 92);
                    else if (mood == 2) tint = Color.FromArgb(46, 20, 115, 143);
                    else if (mood == 3) tint = Color.FromArgb(36, 158, 194, 240);
                    else if (mood == 4) tint = Color.FromArgb(71, 5, 10, 26);
                    if (tint.A > 0)
                        dc.DrawRectangle(new SolidColorBrush(tint), null, canvasRect);
                }

                if (needsVig)
                {
                    double v = Math.Max(0, Math.Min(100, vignette)) / 100.0;
                    byte edgeAlpha = (byte)Math.Round(204 * v);
                    var grad = new RadialGradientBrush {
                        Center = new Point(0.5, 0.5),
                        GradientOrigin = new Point(0.5, 0.5),
                        RadiusX = 0.72,
                        RadiusY = 0.72
                    };
                    grad.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0));
                    grad.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.45));
                    grad.GradientStops.Add(new GradientStop(Color.FromArgb(edgeAlpha, 4, 6, 14), 1.0));
                    dc.DrawRectangle(grad, null, canvasRect);
                }

                if (needsLight)
                {
                    var lm = new LightMap(scene.Dynamic ? null : baseImage, outW, outH);
                    BitmapSource glow = lm.Illuminate(scene.Points);
                    if (glow != null) dc.DrawImage(glow, canvasRect);
                }

                if (needsShade)
                {
                    double alpha = Math.Max(0, Math.Min(0.85, 1.0 - scene.Light / 100.0));
                    byte a = (byte)Math.Round(alpha * 255);
                    if (a > 0) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(a, 0, 0, 0)), null, canvasRect);
                }
            }

            var rtb = new RenderTargetBitmap(outW, outH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        public static bool IsNonBlankImage(BitmapSource image)
        {
            if (image == null || image.PixelWidth < 4 || image.PixelHeight < 4) return false;
            try
            {
                const int w = 16, h = 16;
                var scaled = new TransformedBitmap(image, new ScaleTransform(w / (double)image.PixelWidth, h / (double)image.PixelHeight));
                var conv = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
                byte[] pixels = new byte[w * h * 4];
                conv.CopyPixels(pixels, w * 4, 0);
                int lit = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte b = pixels[i], g = pixels[i + 1], r = pixels[i + 2], a = pixels[i + 3];
                    if (a > 20 && Math.Max(r, Math.Max(g, b)) > 12) lit++;
                }
                return lit >= 6;
            }
            catch (Exception) { return false; }
        }
    }

    // Renders a clean native-resolution frame of any Web / WebGL / 2.5D / Video /
    // Package scene offscreen without disturbing the live desktop wallpaper or
    // burning a frozen clock / music capsule onto Windows Lock Screen.
    sealed class OffscreenWebCapturer
    {
        readonly Scene scene;
        readonly int targetWidth;
        readonly int targetHeight;
        readonly double dpiScale;
        readonly double? initialSeekSeconds;
        readonly TaskCompletionSource<BitmapSource> tcs = new TaskCompletionSource<BitmapSource>();
        Window window;
        LocalPage page;
        DispatcherTimer timeoutTimer;
        bool finished;

        public OffscreenWebCapturer(Scene scene, int targetWidth, int targetHeight, double dpiScale, double? initialSeekSeconds)
        {
            this.scene = scene;
            this.targetWidth = Math.Max(640, targetWidth);
            this.targetHeight = Math.Max(480, targetHeight);
            this.dpiScale = Math.Max(1.0, dpiScale);
            this.initialSeekSeconds = initialSeekSeconds;
        }

        public Task<BitmapSource> CaptureAsync()
        {
            try
            {
                int mode = scene.Video ? 1 : scene.VivifiedPhoto ? 2 : 0;
                page = new LocalPage(scene.FileName, mode, true, initialSeekSeconds);
                page.SetQuality(60, Math.Max(1.5, Math.Min(2.0, dpiScale)));
                page.SetSpeed(Math.Max(0.25, scene.Speed / 100.0));

                // Strip transient clock & music overlays so Windows Lock Screen stays clean.
                var cleanProps = scene.Props == null
                    ? new List<SceneProp>()
                    : scene.Props.ConvertAll(p => p.Copy());
                SetProp(cleanProps, "_clock", "0");
                SetProp(cleanProps, "_music", "0");
                page.SetProps(cleanProps);

                page.OnReady = () => OnPageReadyAsync();

                double initW = targetWidth / dpiScale;
                double initH = targetHeight / dpiScale;
                window = new Window {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    UseLayoutRounding = false,
                    Background = Brushes.Black,
                    Left = -32000,
                    Top = -32000,
                    Width = initW,
                    Height = initH,
                    Content = page
                };
                window.Show();

                // Match exact physical pixel target against the window's actual WPF DPI.
                var source = PresentationSource.FromVisual(window);
                if (source != null && source.CompositionTarget != null)
                {
                    double sx = Math.Max(1.0, source.CompositionTarget.TransformToDevice.M11);
                    double sy = Math.Max(1.0, source.CompositionTarget.TransformToDevice.M22);
                    window.Width = targetWidth / sx;
                    window.Height = targetHeight / sy;
                }
                WebViewInput.EnsurePassThrough();

                timeoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(scene.Video ? 6500 : 5000) };
                timeoutTimer.Tick += (o, e) => Finish(null);
                timeoutTimer.Start();
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "OffscreenWebCapturer start failed: " + ex.Message);
                Finish(null);
            }
            return tcs.Task;
        }

        async void OnPageReadyAsync()
        {
            if (finished || page == null) return;
            try
            {
                if (scene.Video)
                {
                    await page.WaitForVideoFrameAsync(2600);
                    if (finished || page == null) return;
                    await Task.Delay(200);
                }
                else
                {
                    // Allow WebGL shaders (RK4 LUT bake, 2.8K artwork decode, 2.5D canvas) to settle.
                    await Task.Delay(950);
                }
                if (finished || page == null) return;
                BitmapSource snap = await page.CaptureSnapshotAsync(true);
                Finish(snap);
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "OffscreenWebCapturer snap failed: " + ex.Message);
                Finish(null);
            }
        }

        static void SetProp(List<SceneProp> props, string key, string value)
        {
            for (int i = 0; i < props.Count; i++)
            {
                if (props[i] != null && props[i].Key == key)
                {
                    props[i].Value = value;
                    return;
                }
            }
            props.Add(new SceneProp { Key = key, Value = value });
        }

        public void Cancel()
        {
            Finish(null);
        }

        void Finish(BitmapSource image)
        {
            if (finished) return;
            finished = true;
            if (timeoutTimer != null)
            {
                timeoutTimer.Stop();
                timeoutTimer = null;
            }
            var lp = page;
            page = null;
            if (lp != null)
            {
                try { lp.Pause(true); } catch (Exception) { }
                try { lp.Dispose(); } catch (Exception) { }
            }
            var win = window;
            window = null;
            if (win != null)
            {
                try { win.Content = null; win.Close(); } catch (Exception) { }
            }
            tcs.TrySetResult(image);
        }
    }

    // Zero-dependency WinRT reflection bridge for Windows.System.UserProfile.LockScreen.
    static class WinRtLockScreen
    {
        const BindingFlags StaticPublic = BindingFlags.Public | BindingFlags.Static;
        const BindingFlags InstancePublic = BindingFlags.Public | BindingFlags.Instance;

        static Type lockScreenType;
        static Type storageFileType;
        static Type asyncInfoType;
        static PropertyInfo asyncStatusProp;
        static PropertyInfo asyncErrorProp;
        static Type dataReaderType;
        static Type dataWriterType;
        static Type memStreamType;
        static bool resolved;

        static bool EnsureTypes()
        {
            if (resolved) return lockScreenType != null && asyncInfoType != null && asyncStatusProp != null;
            resolved = true;
            try
            {
                lockScreenType = Type.GetType("Windows.System.UserProfile.LockScreen, Windows.System.UserProfile, ContentType=WindowsRuntime");
                storageFileType = Type.GetType("Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime");
                asyncInfoType = Type.GetType("Windows.Foundation.IAsyncInfo, Windows.Foundation, ContentType=WindowsRuntime");
                dataReaderType = Type.GetType("Windows.Storage.Streams.DataReader, Windows.Storage.Streams, ContentType=WindowsRuntime");
                dataWriterType = Type.GetType("Windows.Storage.Streams.DataWriter, Windows.Storage.Streams, ContentType=WindowsRuntime");
                memStreamType = Type.GetType("Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType=WindowsRuntime");
                if (asyncInfoType != null)
                {
                    asyncStatusProp = asyncInfoType.GetProperty("Status", InstancePublic);
                    asyncErrorProp = asyncInfoType.GetProperty("ErrorCode", InstancePublic);
                }
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "WinRT type resolution failed: " + ex.Message);
            }
            return lockScreenType != null && asyncInfoType != null && asyncStatusProp != null;
        }

        public static string TryGetOriginalImagePath()
        {
            if (!EnsureTypes()) return null;
            try
            {
                PropertyInfo prop = lockScreenType.GetProperty("OriginalImageFile", StaticPublic);
                if (prop == null) return null;
                Uri uri = prop.GetValue(null, null) as Uri;
                if (uri != null && uri.IsFile) return uri.LocalPath;
            }
            catch (Exception ex) { Diag.Log("lockscreen", "OriginalImageFile read failed: " + ex.Message); }
            return null;
        }

        public static byte[] TryReadCurrentImageBytes(long maxBytes)
        {
            if (!EnsureTypes() || dataReaderType == null) return null;
            object stream = null;
            object reader = null;
            try
            {
                MethodInfo getStream = lockScreenType.GetMethod("GetImageStream", StaticPublic);
                if (getStream == null) return null;
                stream = getStream.Invoke(null, null);
                if (stream == null) return null;

                Type streamType = getStream.ReturnType;
                ulong totalSize = Convert.ToUInt64(streamType.GetProperty("Size", InstancePublic).GetValue(stream, null), CultureInfo.InvariantCulture);
                if (totalSize == 0 || totalSize > (ulong)maxBytes) return null;

                object input = streamType.GetMethod("GetInputStreamAt", InstancePublic).Invoke(stream, new object[] { (ulong)0 });
                reader = Activator.CreateInstance(dataReaderType, new object[] { input });
                MethodInfo loadAsync = dataReaderType.GetMethod("LoadAsync", InstancePublic);
                MethodInfo readBytes = dataReaderType.GetMethod("ReadBytes", InstancePublic);

                using (var ms = new MemoryStream((int)totalSize))
                {
                    ulong remaining = totalSize;
                    while (remaining > 0)
                    {
                        uint chunk = remaining > 1048576UL ? 1048576U : (uint)remaining;
                        object op = loadAsync.Invoke(reader, new object[] { chunk });
                        object loadedObj = AwaitAsync(op, loadAsync.ReturnType, 8000);
                        uint loaded = Convert.ToUInt32(loadedObj, CultureInfo.InvariantCulture);
                        if (loaded == 0) break;
                        byte[] buf = new byte[loaded];
                        readBytes.Invoke(reader, new object[] { buf });
                        ms.Write(buf, 0, buf.Length);
                        remaining -= loaded;
                    }
                    return ms.Length > 0 ? ms.ToArray() : null;
                }
            }
            catch (Exception ex)
            {
                Diag.Log("lockscreen", "GetImageStream read failed: " + ex.Message);
                return null;
            }
            finally
            {
                DisposeIfNeeded(reader);
                DisposeIfNeeded(stream);
            }
        }

        public static void SetImage(string filePath, byte[] imageBytes)
        {
            if (!EnsureTypes())
                throw new NotSupportedException("当前 Windows 系统不支持系统锁屏接口（需要 Windows 10 或 Windows 11）。");

            Exception fileErr = null;
            // 1. Prefer SetImageFileAsync so Windows also records OriginalImageFile cleanly.
            if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath) && storageFileType != null)
            {
                try
                {
                    SetImageByFile(filePath);
                    return;
                }
                catch (Exception ex)
                {
                    fileErr = Unwrap(ex);
                    Diag.Log("lockscreen", "SetImageFileAsync failed, trying SetImageStreamAsync: " + fileErr.Message);
                }
            }

            // 2. Fallback to InMemoryRandomAccessStream + SetImageStreamAsync (bypasses StorageFile path ACLs).
            if (imageBytes != null && imageBytes.Length > 0 && memStreamType != null && dataWriterType != null)
            {
                try
                {
                    SetImageByStream(imageBytes);
                    return;
                }
                catch (Exception ex)
                {
                    Exception streamErr = Unwrap(ex);
                    Diag.Log("lockscreen", "SetImageStreamAsync failed: " + streamErr.Message);
                    throw new InvalidOperationException("系统拒绝更新锁屏壁纸：" + streamErr.Message, streamErr);
                }
            }

            if (fileErr != null)
                throw new InvalidOperationException("系统拒绝更新锁屏壁纸：" + fileErr.Message, fileErr);
            throw new InvalidOperationException("无法调用 Windows 锁屏接口更新锁屏壁纸。");
        }

        static void SetImageByFile(string filePath)
        {
            MethodInfo getFile = storageFileType.GetMethod("GetFileFromPathAsync", StaticPublic);
            MethodInfo setFile = lockScreenType.GetMethod("SetImageFileAsync", StaticPublic);
            if (getFile == null || setFile == null)
                throw new MissingMethodException("LockScreen.SetImageFileAsync");

            object fileOp = getFile.Invoke(null, new object[] { Path.GetFullPath(filePath) });
            object storageFile = AwaitAsync(fileOp, getFile.ReturnType, 8000);
            if (storageFile == null)
                throw new IOException("无法打开锁屏图像文件。");

            object setOp = setFile.Invoke(null, new object[] { storageFile });
            AwaitAsync(setOp, setFile.ReturnType, 12000);
        }

        static void SetImageByStream(byte[] bytes)
        {
            MethodInfo setStream = lockScreenType.GetMethod("SetImageStreamAsync", StaticPublic);
            if (setStream == null)
                throw new MissingMethodException("LockScreen.SetImageStreamAsync");

            object stream = null;
            object writer = null;
            try
            {
                stream = Activator.CreateInstance(memStreamType);
                object output = memStreamType.GetMethod("GetOutputStreamAt", InstancePublic).Invoke(stream, new object[] { (ulong)0 });
                writer = Activator.CreateInstance(dataWriterType, new object[] { output });
                dataWriterType.GetMethod("WriteBytes", InstancePublic).Invoke(writer, new object[] { bytes });

                MethodInfo storeAsync = dataWriterType.GetMethod("StoreAsync", InstancePublic);
                object storeOp = storeAsync.Invoke(writer, null);
                AwaitAsync(storeOp, storeAsync.ReturnType, 8000);

                MethodInfo flushAsync = dataWriterType.GetMethod("FlushAsync", InstancePublic);
                object flushOp = flushAsync.Invoke(writer, null);
                AwaitAsync(flushOp, flushAsync.ReturnType, 8000);

                dataWriterType.GetMethod("DetachStream", InstancePublic).Invoke(writer, null);
                memStreamType.GetMethod("Seek", InstancePublic).Invoke(stream, new object[] { (ulong)0 });

                object setOp = setStream.Invoke(null, new object[] { stream });
                AwaitAsync(setOp, setStream.ReturnType, 12000);
            }
            finally
            {
                DisposeIfNeeded(writer);
                DisposeIfNeeded(stream);
            }
        }

        static object AwaitAsync(object operation, Type operationType, int timeoutMs)
        {
            if (operation == null || operationType == null)
                throw new InvalidOperationException("WinRT 异步调用返回空对象。");
            MethodInfo getResults = operationType.GetMethod("GetResults", InstancePublic);
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                int code = AsyncStatusCode(asyncStatusProp.GetValue(operation, null));
                if (code == 1)
                {
                    if (getResults == null) return null;
                    return getResults.Invoke(operation, null);
                }
                if (code == 2) throw new OperationCanceledException("系统取消了锁屏更新请求。");
                if (code == 3)
                {
                    Exception err = asyncErrorProp != null ? asyncErrorProp.GetValue(operation, null) as Exception : null;
                    if (err != null) throw err;
                    if (getResults != null) getResults.Invoke(operation, null);
                    throw new InvalidOperationException("WinRT 异步调用失败。");
                }
                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException("等待 Windows 锁屏更新超时。");
                Thread.Sleep(10);
            }
        }

        static int AsyncStatusCode(object status)
        {
            if (status == null) return -1;
            string text = status as string;
            if (text != null)
            {
                if (string.Equals(text, "Started", StringComparison.OrdinalIgnoreCase)) return 0;
                if (string.Equals(text, "Completed", StringComparison.OrdinalIgnoreCase)) return 1;
                if (string.Equals(text, "Canceled", StringComparison.OrdinalIgnoreCase)) return 2;
                if (string.Equals(text, "Error", StringComparison.OrdinalIgnoreCase)) return 3;
            }
            try { return Convert.ToInt32(status, CultureInfo.InvariantCulture); }
            catch (Exception) { return -1; }
        }

        static Exception Unwrap(Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null)
                ex = ex.InnerException;
            return ex;
        }

        static void DisposeIfNeeded(object obj)
        {
            var disp = obj as IDisposable;
            if (disp != null)
            {
                try { disp.Dispose(); } catch (Exception) { }
            }
        }
    }
}
