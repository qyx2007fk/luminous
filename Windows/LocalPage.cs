using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Luminous
{
    sealed class LocalPage : Grid, IDisposable
    {
        static Task<CoreWebView2Environment> sharedEnvironment;
        static readonly object runtimeLock = new object();
        static string hostRuntimeDir;
        static string builtinRuntimeDir;
        static string environmentFolderOverride;

        readonly string file;
        readonly int pageMode; // 0 = scene, 1 = video, 2 = photo
        readonly bool immediateShow;
        readonly double? initialSeekSeconds;
        readonly CenterFillImage still = new CenterFillImage();
        WebView2CompositionControl browser;
        bool paused, disposed, ready;
        double speed = 1;
        int fps = 60;
        double quality = 1.5;
        string propsJson = "{}";
        MediaTelemetry lastMedia = MediaTelemetry.Empty;
        int generation;
        public Action<SceneSchema> OnSchema;
        public Action OnReady;
        public bool IsReadyForSnapshot { get { return ready && !disposed && browser != null && browser.CoreWebView2 != null; } }

        public LocalPage(string name, int mode)
            : this(name, mode, false, null)
        {
        }

        public LocalPage(string name, int mode, bool immediateShow, double? initialSeekSeconds)
        {
            file = name;
            pageMode = mode;
            this.immediateShow = immediateShow;
            this.initialSeekSeconds = initialSeekSeconds;
            IsHitTestVisible = false;
            if (!immediateShow)
            {
                if (Images.Builtins.Exists(item => item.FileName == file))
                {
                    try { still.Source = Images.Resource("t" + Path.GetFileNameWithoutExtension(file) + ".jpg", 1280); }
                    catch (Exception) { }
                }
                else if (pageMode == 2 && Store.IsLocal(file))
                {
                    try
                    {
                        using (var f = File.OpenRead(Path.Combine(Store.Folder, file))) still.Source = Images.Decode(f, 1280);
                    }
                    catch (Exception) { }
                }
                Children.Add(still);
            }
            Loaded += (o, e) => Start();
        }

        static void EnsureRuntimeExtracted()
        {
            lock (runtimeLock)
            {
                if (hostRuntimeDir != null && Directory.Exists(hostRuntimeDir) && Directory.Exists(builtinRuntimeDir))
                    return;
                var ver = Assembly.GetExecutingAssembly().GetName().Version;
                string tag = ver == null ? "3.0" : (ver.Major + "." + ver.Minor + "." + ver.Build);
                string root = Path.Combine(Store.Folder, "Runtime", "v" + tag);
                string hostDir = Path.Combine(root, "Host");
                string builtinDir = Path.Combine(root, "Builtins");
                Directory.CreateDirectory(hostDir);
                Directory.CreateDirectory(builtinDir);

                ExtractResource("frame.html", Path.Combine(hostDir, "frame.html"));
                ExtractResource("video.html", Path.Combine(hostDir, "video.html"));
                ExtractResource("photo.html", Path.Combine(hostDir, "photo.html"));
                foreach (var item in Images.Builtins)
                {
                    if (item.Web)
                        ExtractResource(item.FileName, Path.Combine(builtinDir, item.FileName));
                }
                hostRuntimeDir = hostDir;
                builtinRuntimeDir = builtinDir;
            }
        }

        static void ExtractResource(string resourceName, string targetPath)
        {
            using (var src = Images.Open(resourceName))
            {
                if (src == null) return;
                // Content hash instead of length: asset hotfixes with an unchanged
                // assembly version (or same-length edits) must replace stale
                // extracted pages, and a corrupted cache of equal length heals.
                byte[] wanted;
                using (var sha = SHA256.Create()) wanted = sha.ComputeHash(src);
                if (File.Exists(targetPath))
                {
                    try
                    {
                        using (var existing = File.OpenRead(targetPath))
                        using (var sha = SHA256.Create())
                        {
                            if (sha.ComputeHash(existing).SequenceEqual(wanted)) return;
                        }
                    }
                    catch (Exception) { }
                }
                src.Position = 0;
                string tmp = targetPath + ".tmp";
                using (var dst = File.Create(tmp)) src.CopyTo(dst);
                if (File.Exists(targetPath)) File.Replace(tmp, targetPath, null);
                else File.Move(tmp, targetPath);
            }
        }

        static Task<CoreWebView2Environment> GetEnvironmentAsync()
        {
            if (sharedEnvironment == null || sharedEnvironment.IsFaulted || sharedEnvironment.IsCanceled)
            {
                var options = new CoreWebView2EnvironmentOptions(
                    "--disable-background-networking --disable-sync --no-first-run " +
                    "--disable-background-timer-throttling --disable-backgrounding-occluded-windows " +
                    "--disable-renderer-backgrounding --autoplay-policy=no-user-gesture-required");
                string userDataFolder = string.IsNullOrEmpty(environmentFolderOverride)
                    ? Path.Combine(Store.Folder, "WebView2")
                    : environmentFolderOverride;
                sharedEnvironment = CoreWebView2Environment.CreateAsync(
                    null, userDataFolder, options);
            }
            return sharedEnvironment;
        }

        // A separate process (Luminous.scr) must not race the editor for the
        // same WebView2 user-data folder. Call once before creating any page.
        public static void SetEnvironmentFolder(string folder)
        {
            environmentFolderOverride = folder;
        }

        void ResolveSceneMapping(out string sceneFolder, out string entryRel, out string singleFileOnly)
        {
            EnsureRuntimeExtracted();
            if (Images.Builtins.Exists(item => item.FileName == file))
            {
                sceneFolder = builtinRuntimeDir;
                entryRel = file;
                singleFileOnly = file;
                return;
            }
            if (file.EndsWith("/index.html", StringComparison.OrdinalIgnoreCase))
            {
                string id = file.Substring(0, file.IndexOf('/'));
                sceneFolder = Path.Combine(Store.Folder, id);
                entryRel = "index.html";
                singleFileOnly = null;
                return;
            }
            sceneFolder = Store.Folder;
            entryRel = file;
            singleFileOnly = file;
        }

        static bool AllowedHost(Uri uri)
        {
            if (uri == null) return false;
            if (uri.Scheme == "about" || uri.Scheme == "data" || uri.Scheme == "blob") return true;
            if (uri.Scheme == "https" && (uri.Host.Equals("luminous.host", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("luminous.scene", StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        public void SendPointer(double nx, double ny, bool active, bool down)
        {
            var web = browser;
            if (!ready || paused || disposed || web == null || web.CoreWebView2 == null) return;
            var ci = CultureInfo.InvariantCulture;
            var json = new StringBuilder(96);
            json.Append("{\"type\":\"luminous:pointer\",\"x\":").Append(nx.ToString("0.####", ci));
            json.Append(",\"y\":").Append(ny.ToString("0.####", ci));
            json.Append(",\"active\":").Append(active ? "true" : "false");
            json.Append(",\"down\":").Append(down ? "true" : "false").Append('}');
            try { web.CoreWebView2.PostWebMessageAsJson(json.ToString()); } catch (Exception) { }
        }

        public void SendAudio(AudioTelemetry frame)
        {
            var web = browser;
            if (!ready || paused || disposed || web == null || web.CoreWebView2 == null || frame == null) return;
            try { web.CoreWebView2.PostWebMessageAsJson(frame.ToWebMessageJson()); } catch (Exception) { }
        }

        public void SendMedia(MediaTelemetry info)
        {
            lastMedia = info ?? MediaTelemetry.Empty;
            var web = browser;
            if (!ready || disposed || web == null || web.CoreWebView2 == null) return;
            try { var _ = web.CoreWebView2.ExecuteScriptAsync("luminousMedia(" + lastMedia.ToJson() + ")"); } catch (Exception) { }
        }

        public void SetSpeed(double rate)
        {
            speed = rate;
            PushConfig();
        }

        public void SetQuality(int targetFps, double qualityScale)
        {
            fps = targetFps;
            quality = qualityScale;
            PushConfig();
        }

        public void SetProps(List<SceneProp> props)
        {
            propsJson = SceneSchema.SerializePropsJson(props);
            PushProps();
        }

        void PushConfig()
        {
            var web = browser;
            if (!ready || disposed || web == null || web.CoreWebView2 == null) return;
            string js = string.Format(CultureInfo.InvariantCulture, "luminousConfig({0:0.###},{1},{2:0.##})",
                speed, fps, quality);
            try { var _ = web.CoreWebView2.ExecuteScriptAsync(js); } catch (Exception) { }
        }

        void PushProps()
        {
            var web = browser;
            if (!ready || disposed || web == null || web.CoreWebView2 == null) return;
            try { var _ = web.CoreWebView2.ExecuteScriptAsync("luminousProps(" + propsJson + ")"); } catch (Exception) { }
        }

        void ApplyPauseToWeb()
        {
            var web = browser;
            if (!ready || disposed || web == null || web.CoreWebView2 == null) return;
            try { var _ = web.CoreWebView2.ExecuteScriptAsync(paused ? "luminousPause(true)" : "luminousPause(false)"); }
            catch (Exception) { }
        }

        async void Start()
        {
            // The preview page starts hidden/covered or minimized. WebView2's
            // D3DImage host cannot initialize on a minimized owner window, so
            // defer creation until Pause(false) explicitly resumes this page.
            if (disposed || paused || !IsLoaded || browser != null) return;
            try
            {
                string sceneFolder, entryRel, singleFileOnly;
                ResolveSceneMapping(out sceneFolder, out entryRel, out singleFileOnly);
                Diag.Log("page", "Start file=" + file + " mode=" + pageMode + " root=" + sceneFolder + " entry=" + entryRel);

                var web = new WebView2CompositionControl {
                    DefaultBackgroundColor = System.Drawing.Color.Transparent
                };
                browser = web;
                ready = false;
                if (!immediateShow)
                {
                    still.BeginAnimation(OpacityProperty, null);
                    still.Opacity = 1;
                }
                Children.Insert(0, web);
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                if (web != browser) return;
                var env = await GetEnvironmentAsync();
                if (web != browser) return;
                Diag.Log("page", "Environment ready for " + file);
                var controllerOptions = env.CreateCoreWebView2ControllerOptions();
                controllerOptions.IsInPrivateModeEnabled = true;
                await web.EnsureCoreWebView2Async(env, controllerOptions);
                if (web != browser) return;
                Diag.Log("page", "CoreWebView2 ready for " + file);
                var core = web.CoreWebView2;
                WebViewInput.EnsurePassThrough();
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsWebMessageEnabled = true;
                core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.IsMuted = true;
                core.NewWindowRequested += (o, e) => e.Handled = true;
                core.PermissionRequested += (o, e) => e.State = CoreWebView2PermissionState.Deny;
                core.DownloadStarting += (o, e) => e.Cancel = true;
                core.ProcessFailed += (o, e) => Diag.Log("page", "ProcessFailed file=" + file + " kind=" + e.ProcessFailedKind);

                core.SetVirtualHostNameToFolderMapping("luminous.host", hostRuntimeDir, CoreWebView2HostResourceAccessKind.Allow);
                core.SetVirtualHostNameToFolderMapping("luminous.scene", sceneFolder, CoreWebView2HostResourceAccessKind.Allow);

                core.WebMessageReceived += (o, e) => {
                    if (web != browser || disposed) return;
                    try
                    {
                        string msg = e.TryGetWebMessageAsString();
                        var schema = SceneSchema.ParseJson(msg);
                        if (schema != null && OnSchema != null) OnSchema(schema);
                        else if (msg != null && msg.Contains("luminous:runtime-error"))
                            Diag.Log("page", "Runtime error file=" + file + ": " + msg);
                    }
                    catch (Exception) { }
                };

                // Offline guarantee: WebResourceRequested covers http(s)/file
                // subresources, but Chromium WebSocket handshakes bypass it.
                // Block them at the network stack and before page scripts run,
                // matching macOS' wss?:// content rule for imported packages.
                try
                {
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(
                        "(function(){try{var deny=function(){throw new DOMException('Offline wallpaper: network access is disabled','SecurityError');};" +
                        "Object.defineProperty(window,'WebSocket',{value:deny,writable:false,configurable:false});}catch(e){}" +
                        "function __luminousError(p){try{if(window.chrome&&window.chrome.webview){window.chrome.webview.postMessage(JSON.stringify(p));}" +
                        "else if(window.parent!==window){window.parent.postMessage(p,'*');}}catch(_){}}" +
                        "window.addEventListener('error',function(e){__luminousError({type:'luminous:runtime-error',message:String(e.message||e),source:String(e.filename||''),line:Number(e.lineno||0)});});" +
                        "window.addEventListener('unhandledrejection',function(e){__luminousError({type:'luminous:runtime-error',message:String(e.reason||e)});});" +
                        "})();");
                }
                catch (Exception) { }
                try
                {
                    await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
                    await core.CallDevToolsProtocolMethodAsync("Network.setBlockedURLs", "{\"urls\":[\"ws://*\",\"wss://*\"]}");
                }
                catch (Exception) { }
                if (web != browser || disposed) return;
                Diag.Log("page", "Offline guards installed for " + file);

                string hostUrl = pageMode == 1 ? "https://luminous.host/video.html"
                    : pageMode == 2 ? "https://luminous.host/photo.html"
                    : "https://luminous.host/frame.html";
                core.NavigationStarting += (o, e) => {
                    e.Cancel = !string.Equals(e.Uri, hostUrl, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(e.Uri, "about:blank", StringComparison.OrdinalIgnoreCase);
                };
                core.FrameNavigationStarting += (o, e) => {
                    Uri u;
                    e.Cancel = !Uri.TryCreate(e.Uri, UriKind.Absolute, out u) || !AllowedHost(u);
                };
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (o, e) => {
                    Uri uri;
                    if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out uri) || !AllowedHost(uri))
                    {
                        e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Offline", "");
                        return;
                    }
                    if (singleFileOnly != null && uri.Scheme == "https" && uri.Host.Equals("luminous.scene", StringComparison.OrdinalIgnoreCase))
                    {
                        string reqPath = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
                        if (!reqPath.Equals(singleFileOnly, StringComparison.OrdinalIgnoreCase))
                        {
                            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                        }
                    }
                };

                core.NavigationCompleted += async (o, e) => {
                    Diag.Log("page", "NavigationCompleted file=" + file + " success=" + e.IsSuccess + " status=" + e.WebErrorStatus);
                    if (web != browser || !e.IsSuccess) return;
                    try
                    {
                        string sceneUrl = "https://luminous.scene/" + Uri.EscapeDataString(entryRel).Replace("%2F", "/");
                        string call = pageMode == 1 ? ("loadVideoUrl('" + sceneUrl + "')")
                            : pageMode == 2 ? ("loadPhotoUrl('" + sceneUrl + "')")
                            : ("loadSceneUrl('" + sceneUrl + "')");
                        await core.ExecuteScriptAsync(call);
                        Diag.Log("page", "Entry script issued for " + file);
                        if (web != browser) return;
                        ready = true;
                        PushConfig();
                        PushProps();
                        if (pageMode == 1 && initialSeekSeconds.HasValue && initialSeekSeconds.Value > 0)
                        {
                            string seekJs = string.Format(CultureInfo.InvariantCulture, "if(typeof luminousSeek==='function')luminousSeek({0:0.###});", initialSeekSeconds.Value);
                            try { await core.ExecuteScriptAsync(seekJs); } catch (Exception) { }
                        }
                        if (!immediateShow && lastMedia != null && !string.IsNullOrEmpty(lastMedia.Title))
                            try { var _ = core.ExecuteScriptAsync("luminousMedia(" + lastMedia.ToJson() + ")"); } catch (Exception) { }
                        ApplyPauseToWeb();
                        if (OnReady != null) OnReady();
                        if (!immediateShow)
                        {
                            await Task.Delay(140);
                            if (web != browser || disposed || paused) return;
                            still.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260)));
                        }
                    }
                    catch (Exception ex) { Diag.Log("page", "NavigationCompleted handler failed: " + ex); if (web == browser) Failure(ex); }
                };
                Diag.Log("page", "Navigate " + hostUrl + " for " + file);
                core.Navigate(hostUrl);
                WebViewInput.EnsurePassThrough();
            }
            catch (Exception ex) { Diag.Log("page", "Start failed: " + ex); if (!disposed) Failure(ex); }
        }

        void Failure(Exception error)
        {
            Diag.Log("page", "Failure " + file + ": " + error.Message);
            Release();
            Children.Add(new TextBlock { Text = "无法载入动态壁纸，请检查 Edge WebView2 运行时。\n" + error.Message,
                Foreground = Brushes.White, Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap });
        }

        void Release()
        {
            ready = false;
            var web = browser;
            browser = null;
            if (web == null) return;
            Children.Remove(web);
            web.Dispose();
        }

        public async Task<double?> QueryVideoCurrentTimeAsync()
        {
            var web = browser;
            if (pageMode != 1 || !IsReadyForSnapshot || web == null || web.CoreWebView2 == null) return null;
            try
            {
                string raw = await web.CoreWebView2.ExecuteScriptAsync(
                    "(function(){var v=document.getElementById('v');return (v&&isFinite(v.currentTime))?v.currentTime:-1;})()");
                double sec;
                if (double.TryParse((raw ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out sec) && sec >= 0)
                    return sec;
            }
            catch (Exception) { }
            return null;
        }

        public async Task<bool> WaitForVideoFrameAsync(int timeoutMs)
        {
            var web = browser;
            if (pageMode != 1 || !IsReadyForSnapshot || web == null || web.CoreWebView2 == null) return false;
            var deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(200, timeoutMs));
            while (DateTime.UtcNow < deadline)
            {
                if (disposed || web != browser || web.CoreWebView2 == null) return false;
                try
                {
                    string raw = await web.CoreWebView2.ExecuteScriptAsync(
                        "(function(){var v=document.getElementById('v');return !!(v&&v.readyState>=2&&v.videoWidth>0&&!v.seeking);})()");
                    if (string.Equals((raw ?? "").Trim(), "true", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (Exception) { return false; }
                await Task.Delay(90);
            }
            return false;
        }

        public async Task<BitmapSource> CaptureSnapshotAsync(bool hideTransientOverlays)
        {
            var web = browser;
            if (!IsReadyForSnapshot || web == null || web.CoreWebView2 == null) return null;
            var core = web.CoreWebView2;
            bool overlaysHidden = false;
            try
            {
                if (hideTransientOverlays)
                {
                    await core.ExecuteScriptAsync(
                        "(function(){" +
                        "window.__luminousSnapHideClock=true;" +
                        "['clock','music'].forEach(function(id){" +
                        "var el=document.getElementById(id);" +
                        "if(el){el.dataset.lumSnapVis=el.style.visibility||'';el.style.visibility='hidden';}" +
                        "});" +
                        "})();");
                    overlaysHidden = true;
                    await Task.Delay(65);
                }
                if (disposed || web != browser || web.CoreWebView2 == null) return null;
                using (var ms = new MemoryStream())
                {
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
                    if (ms.Length <= 0) return null;
                    ms.Position = 0;
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.StreamSource = ms;
                    img.EndInit();
                    img.Freeze();
                    return img;
                }
            }
            catch (Exception ex)
            {
                Diag.Log("page", "CaptureSnapshotAsync failed file=" + file + ": " + ex.Message);
                return null;
            }
            finally
            {
                if (overlaysHidden && !disposed && web == browser && web.CoreWebView2 != null)
                {
                    try
                    {
                        var _ = core.ExecuteScriptAsync(
                            "(function(){" +
                            "window.__luminousSnapHideClock=false;" +
                            "['clock','music'].forEach(function(id){" +
                            "var el=document.getElementById(id);" +
                            "if(el&&el.dataset.lumSnapVis!==undefined){el.style.visibility=el.dataset.lumSnapVis;delete el.dataset.lumSnapVis;}" +
                            "});" +
                            "})();");
                    }
                    catch (Exception) { }
                }
            }
        }

        public void Pause(bool value)
        {
            if (value == paused || disposed) return;
            paused = value;
            generation++;
            if (browser == null && !paused) { Start(); return; }
            ApplyPauseToWeb();
            if (!immediateShow && !paused && ready && still.Opacity > 0.01)
                still.BeginAnimation(OpacityProperty, new DoubleAnimation(still.Opacity, 0, TimeSpan.FromMilliseconds(240)));
        }

        public void Dispose()
        {
            disposed = true;
            generation++;
            Release();
        }
    }
}
