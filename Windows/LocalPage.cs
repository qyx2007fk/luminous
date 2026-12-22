using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

        readonly string file;
        readonly int pageMode; // 0 = scene, 1 = video, 2 = photo
        readonly Image still = new Image { Stretch = Stretch.UniformToFill };
        WebView2CompositionControl browser;
        bool paused, disposed, ready;
        double speed = 1;
        int fps = 60;
        double quality = 1.5;
        string propsJson = "{}";
        MediaTelemetry lastMedia = MediaTelemetry.Empty;
        int generation;
        public Action<SceneSchema> OnSchema;

        public LocalPage(string name, int mode)
        {
            file = name;
            pageMode = mode;
            IsHitTestVisible = false;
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
                hostRuntimeDir = Path.Combine(root, "Host");
                builtinRuntimeDir = Path.Combine(root, "Builtins");
                Directory.CreateDirectory(hostRuntimeDir);
                Directory.CreateDirectory(builtinRuntimeDir);

                ExtractResource("frame.html", Path.Combine(hostRuntimeDir, "frame.html"));
                ExtractResource("video.html", Path.Combine(hostRuntimeDir, "video.html"));
                ExtractResource("photo.html", Path.Combine(hostRuntimeDir, "photo.html"));
                foreach (var item in Images.Builtins)
                {
                    if (item.Web)
                        ExtractResource(item.FileName, Path.Combine(builtinRuntimeDir, item.FileName));
                }
            }
        }

        static void ExtractResource(string resourceName, string targetPath)
        {
            using (var src = Images.Open(resourceName))
            {
                if (src == null) return;
                if (File.Exists(targetPath) && new FileInfo(targetPath).Length == src.Length) return;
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
                sharedEnvironment = CoreWebView2Environment.CreateAsync(
                    null, Path.Combine(Store.Folder, "WebView2"), options);
            }
            return sharedEnvironment;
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
            string js = string.Format(ci, "luminousPointer({0:0.####},{1:0.####},{2},{3})",
                nx, ny, active ? 1 : 0, down ? 1 : 0);
            try { var _ = web.CoreWebView2.ExecuteScriptAsync(js); } catch (Exception) { }
        }

        public void SendAudio(AudioTelemetry frame)
        {
            var web = browser;
            if (!ready || paused || disposed || web == null || web.CoreWebView2 == null || frame == null) return;
            try { var _ = web.CoreWebView2.ExecuteScriptAsync(frame.ToJsCall()); } catch (Exception) { }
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
            if (disposed || !IsLoaded || browser != null) return;
            try
            {
                string sceneFolder, entryRel, singleFileOnly;
                ResolveSceneMapping(out sceneFolder, out entryRel, out singleFileOnly);

                var web = new WebView2CompositionControl {
                    DefaultBackgroundColor = System.Drawing.Color.Transparent
                };
                browser = web;
                ready = false;
                still.BeginAnimation(OpacityProperty, null);
                still.Opacity = 1;
                Children.Insert(0, web);
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                if (web != browser) return;
                var env = await GetEnvironmentAsync();
                if (web != browser) return;
                var controllerOptions = env.CreateCoreWebView2ControllerOptions();
                controllerOptions.IsInPrivateModeEnabled = true;
                await web.EnsureCoreWebView2Async(env, controllerOptions);
                if (web != browser) return;
                var core = web.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsWebMessageEnabled = true;
                core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.IsMuted = true;
                core.NewWindowRequested += (o, e) => e.Handled = true;
                core.PermissionRequested += (o, e) => e.State = CoreWebView2PermissionState.Deny;
                core.DownloadStarting += (o, e) => e.Cancel = true;

                core.SetVirtualHostNameToFolderMapping("luminous.host", hostRuntimeDir, CoreWebView2HostResourceAccessKind.Allow);
                core.SetVirtualHostNameToFolderMapping("luminous.scene", sceneFolder, CoreWebView2HostResourceAccessKind.Allow);

                core.WebMessageReceived += (o, e) => {
                    if (web != browser || disposed) return;
                    try
                    {
                        string msg = e.TryGetWebMessageAsString();
                        var schema = SceneSchema.ParseJson(msg);
                        if (schema != null && OnSchema != null) OnSchema(schema);
                    }
                    catch (Exception) { }
                };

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
                    if (web != browser || !e.IsSuccess) return;
                    try
                    {
                        string sceneUrl = "https://luminous.scene/" + Uri.EscapeDataString(entryRel).Replace("%2F", "/");
                        string call = pageMode == 1 ? ("loadVideoUrl('" + sceneUrl + "')")
                            : pageMode == 2 ? ("loadPhotoUrl('" + sceneUrl + "')")
                            : ("loadSceneUrl('" + sceneUrl + "')");
                        await core.ExecuteScriptAsync(call);
                        if (web != browser) return;
                        ready = true;
                        PushConfig();
                        PushProps();
                        if (lastMedia != null && !string.IsNullOrEmpty(lastMedia.Title))
                            try { var _ = core.ExecuteScriptAsync("luminousMedia(" + lastMedia.ToJson() + ")"); } catch (Exception) { }
                        ApplyPauseToWeb();
                        await Task.Delay(140);
                        if (web != browser || disposed) return;
                        still.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260)));
                    }
                    catch (Exception ex) { if (web == browser) Failure(ex); }
                };
                core.Navigate(hostUrl);
            }
            catch (Exception ex) { if (!disposed) Failure(ex); }
        }

        void Failure(Exception error)
        {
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

        public void Pause(bool value)
        {
            if (value == paused || disposed) return;
            paused = value;
            generation++;
            if (browser == null && !paused) { Start(); return; }
            ApplyPauseToWeb();
        }

        public void Dispose()
        {
            disposed = true;
            generation++;
            Release();
        }
    }
}
