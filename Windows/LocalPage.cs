using System;
using System.Globalization;
using System.IO;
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
        readonly string file;
        readonly Image still = new Image { Stretch = Stretch.UniformToFill };
        WebView2CompositionControl browser;
        bool paused, disposed, ready;
        double speed = 1;
        int fps = 60;
        double quality = 1.5;
        int generation;

        public LocalPage(string name)
        {
            file = name;
            IsHitTestVisible = false;
            // Immediately display poster thumbnail so switching/mounting never flashes black or white.
            if (Images.Builtins.Exists(item => item.FileName == file))
            {
                try { still.Source = Images.Resource("t" + Path.GetFileNameWithoutExtension(file) + ".jpg", 1280); }
                catch (Exception) { }
            }
            Children.Add(still);
            Loaded += (o, e) => Start();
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

        static bool Allowed(string url)
        {
            return url == "about:blank" || url == "about:srcdoc"
                || (url != null && url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase));
        }

        byte[] ReadBytes()
        {
            if (Images.Builtins.Exists(item => item.FileName == file))
            {
                using (var stream = Images.Open(file))
                using (var copy = new MemoryStream())
                {
                    stream.CopyTo(copy);
                    return copy.ToArray();
                }
            }
            return File.ReadAllBytes(Path.Combine(Store.Folder, file));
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

        void PushConfig()
        {
            var web = browser;
            if (!ready || disposed || web == null || web.CoreWebView2 == null) return;
            string js = string.Format(CultureInfo.InvariantCulture, "luminousConfig({0:0.###},{1},{2:0.##})",
                speed, fps, quality);
            try { var _ = web.CoreWebView2.ExecuteScriptAsync(js); } catch (Exception) { }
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
                var web = new WebView2CompositionControl {
                    DefaultBackgroundColor = System.Drawing.Color.Transparent
                };
                browser = web;
                ready = false;
                still.BeginAnimation(OpacityProperty, null);
                still.Opacity = 1;
                Children.Insert(0, web);
                // The composition control needs its window and visual tree before initialization.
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
                core.Settings.IsWebMessageEnabled = false;
                core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.IsMuted = true;
                core.NewWindowRequested += (o, e) => e.Handled = true;
                core.PermissionRequested += (o, e) => e.State = CoreWebView2PermissionState.Deny;
                core.DownloadStarting += (o, e) => e.Cancel = true;
                // Only the initial NavigateToString call may supply a data document.
                bool first = true;
                core.NavigationStarting += (o, e) => {
                    e.Cancel = !first || !(e.Uri == "about:blank" || e.Uri.StartsWith("data:text/html", StringComparison.Ordinal));
                    first = false;
                };
                core.FrameNavigationStarting += (o, e) => e.Cancel = !Allowed(e.Uri);
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (o, e) => {
                    Uri uri;
                    if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out uri)
                        || (uri.Scheme != "about" && uri.Scheme != "data" && uri.Scheme != "blob"))
                        e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Offline", "");
                };
                byte[] bytes = ReadBytes();
                core.NavigationCompleted += async (o, e) => {
                    if (web != browser || !e.IsSuccess) return;
                    try
                    {
                        await core.ExecuteScriptAsync("wallpaper('" + Convert.ToBase64String(bytes) + "')");
                        if (web != browser) return;
                        ready = true;
                        SetSpeed(speed);
                        ApplyPauseToWeb();
                        await Task.Delay(140);
                        if (web != browser || disposed) return;
                        still.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220)));
                    }
                    catch (Exception ex) { if (web == browser) Failure(ex); }
                };
                using (var reader = new StreamReader(Images.Open("frame.html")))
                    core.NavigateToString(reader.ReadToEnd());
            }
            catch (Exception ex) { if (!disposed) Failure(ex); }
        }

        void Failure(Exception error)
        {
            Release();
            Children.Add(new TextBlock { Text = "无法载入 HTML，请检查 WebView2 运行时。\n" + error.Message,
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
            // Non-destructive pause inside the page avoids WebView2 reload flicker/black flashes.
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
