using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Luminous
{
    sealed class Editor : Window
    {
        static readonly string[] Effects = { "流光", "飘雪", "流星", "萤火", "落樱", "细雨", "气泡", "枫叶", "余烬", "棱晶", "闪星", "飞絮" };
        static readonly string[][] Options = { Effects,
            new[] { "关闭", "星尘", "霓虹", "涟漪", "花火" },
            new[] { "删除光源", "暖阳", "冰蓝", "紫霞", "月白" } };
        static readonly string[][] Captions = { new[] {"动效速度","粒子强度",""},
            new[] {"轨迹大小","轨迹长度","视角跟随"}, new[] {"光照强度","光照范围","画面亮度"} };
        int tab;
        readonly LightEditor pins = new LightEditor();
        PointLight CurrentLight { get { return draft.Points.Count > 0 ? draft.Points[pins.Selected] : null; } }
        static readonly Brush Mint = new SolidColorBrush(Color.FromRgb(124, 235, 208));
        static readonly Brush InkBrush = new SolidColorBrush(Color.FromRgb(11, 17, 25));
        static readonly Brush Gray = new SolidColorBrush(Color.FromRgb(34, 48, 64));
        static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(166, 181, 199));
        static readonly Brush TextPrimary = new SolidColorBrush(Color.FromRgb(242, 246, 250));
        static readonly Brush TextSecondary = new SolidColorBrush(Color.FromRgb(166, 181, 199));
        static readonly Brush CardBg = new SolidColorBrush(Color.FromRgb(23, 35, 50));
        static readonly Brush Stroke = new SolidColorBrush(Color.FromRgb(42, 59, 78));
        static readonly Brush Pending = new SolidColorBrush(Color.FromRgb(240, 190, 122));
        static readonly Brush IdleDot = new SolidColorBrush(Color.FromRgb(126, 143, 164));
        static readonly Brush StaticDot = new SolidColorBrush(Color.FromRgb(155, 184, 214));
        readonly List<Scene> builtins = Images.Builtins;
        readonly List<Border> tiles = new List<Border>();
        readonly Dictionary<Scene, Border> selectionMarks = new Dictionary<Scene, Border>();
        readonly Dictionary<Scene, Border> dropLines = new Dictionary<Scene, Border>();
        const string WallpaperDragFormat = "Luminous.Wallpaper";
        readonly List<Desktop> retiring = new List<Desktop>();
        readonly Grid root;
        Grid previewHost, previewStage, headerBar, contentGrid;
        Border previewSlot, workspaceFrame;
        readonly Wallpaper preview = new Wallpaper();
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        TrayMenu trayMenu;
        LockScreenMenu lockScreenMenu;
        WallpaperMenu wallpaperMenu;
        readonly DispatcherTimer reconnect = new DispatcherTimer();
        readonly DispatcherTimer visibilityWatch = new DispatcherTimer();
        readonly DispatcherTimer statusNoticeTimer = new DispatcherTimer();
        string statusNotice;
        int statusNoticeToken;
        readonly int taskbarCreated = Desktop.RegisterWindowMessage("TaskbarCreated");
        readonly bool backgroundLaunch;
        FullscreenMonitor fullscreenMonitor;
        AudioEngine audioEngine;
        MediaEngine mediaEngine;
        MediaTelemetry lastMedia = MediaTelemetry.Empty;
        SceneSchema currentSchema = SceneSchema.UniversalDefault();
        bool schemaFromPage;
        IntPtr power;
        Store store;
        Desktop desktop = new Desktop();
        SettingsDialog settingsWindow;
        Scene selected, draft;
        bool changing, locked, asleep, screenOff, fullscreenBusy, exiting;
        bool previewCovered;
        bool workspaceFitQueued;
        bool previewFullscreen;
        int attempts;

        T Get<T>(string name) where T : FrameworkElement
        {
            return (T)root.FindName(name);
        }

        void Run(Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Diag.Log("ui", "Action failed: " + ex);
                MessageBox.Show(ex.Message, "Luminous", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        void On(string name, Action action)
        {
            Get<Button>(name).Click += (o, e) => Run(action);
        }

        public Editor(bool backgroundLaunch = false)
        {
            this.backgroundLaunch = backgroundLaunch;
            store = Store.Read();
            store.Settings.LaunchAtLogin = LaunchAtLogin.IsEnabled();
            preview.ApplyPreferences(store.Settings);
            preview.OnSchema = schema => Dispatcher.BeginInvoke(new Action(() => {
                currentSchema = schema ?? new SceneSchema();
                schemaFromPage = schema != null;
                RebuildSchemaPanel();
                if (tab == 0) UpdateInspectorCopy();
                ScheduleWorkspaceFit();
            }));
            Title = "Luminous · 流光壁纸";
            Icon = Images.Resource("icon.png", 64);
            Background = new SolidColorBrush(Color.FromRgb(15, 19, 27));
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            var area = SystemParameters.WorkArea;
            MinWidth = Math.Min(940, Math.Max(640, area.Width - 20));
            MinHeight = Math.Min(640, Math.Max(520, area.Height - 40));
            Width = Math.Min(1020, Math.Max(MinWidth, area.Width - 40));
            Height = Math.Min(696, Math.Max(MinHeight, area.Height - 55));
            using (var stream = Images.Open("Editor.xaml")) root = (Grid)XamlReader.Load(stream);
            Content = root;
            Get<Image>("Logo").Source = Icon;
            workspaceFrame = Get<Border>("WorkspaceFrame");
            // Track the card that hosts the workspace instead of the workspace
            // grid itself: the grid holds pixel-sized preview rows and can be
            // inflated by its own overflow, especially right after a maximized
            // window is restored. The card always follows the window.
            workspaceFrame.SizeChanged += (o, e) => ScheduleWorkspaceFit();
            previewStage = Get<Grid>("PreviewStage");
            previewHost = Get<Grid>("PreviewHost");
            previewSlot = Get<Border>("PreviewSlot");
            headerBar = Get<Grid>("HeaderBar");
            contentGrid = Get<Grid>("ContentGrid");
            root.SizeChanged += (o, e) => LayoutSidebar(contentGrid, e.NewSize.Width);
            root.LayoutUpdated += (o, e) => { if (!previewFullscreen) PlacePreviewHost(); };
            var host = previewHost;
            host.Children.Add(preview);
            host.Children.Add(pins);
            pins.Moved = () => { preview.Render(draft,null); SyncApplyState(); };
            pins.Changed = () => { preview.Render(draft,null); Tools(); };
            host.SizeChanged += (o, e) => {
                if (draft != null) pins.Show(draft, preview.ImageSource);
            };
            foreach (string title in new[] { "场景", "动效", "鼠标", "光照" })
            {
                var tabs = Get<UniformGrid>("Tabs");
                var b = new Button { Content = title, Tag = tabs.Children.Count, Margin = new Thickness(2,0,2,0),
                    Height = 30, Padding = new Thickness(0), FontSize = 12.5, BorderThickness = new Thickness(1) };
                b.Click += (o,e) => { tab = (int)b.Tag; Tools(); };
                tabs.Children.Add(b);
            }
            foreach (string name in new[] { "Speed", "Strength", "Light" })
                Get<Slider>(name).ValueChanged += (o, e) => { if (!changing) Adjust(); };
            On("Import", Import);
            On("ImportFolder", ImportFolder);
            On("Apply", ApplyWallpaper);
            On("LockScreen", OpenLockScreenMenu);
            On("Save", Save);
            On("Reset", () => Select(selected));
            On("Settings", OpenSettings);
            On("Toggle", Toggle);
            On("FullscreenPreviewButton", () => SetPreviewFullscreen(true));
            On("ExitPreviewButton", () => SetPreviewFullscreen(false));
            KeyDown += (o, e) => {
                if (e.Key == Key.Escape && previewFullscreen)
                {
                    SetPreviewFullscreen(false);
                    e.Handled = true;
                }
                else if (e.Key == Key.F11 && !e.IsRepeat)
                {
                    SetPreviewFullscreen(!previewFullscreen);
                    e.Handled = true;
                }
            };
            BuildCards();
            Scene active = store.Active;
            Scene current = active == null ? null : builtins.Concat(store.Saved)
                .FirstOrDefault(s => s.FileName == active.FileName && s.Name == active.Name);
            Select(builtins[0]);
            if (active != null) Run(() => Select(current ?? builtins[0], active));
            if (backgroundLaunch && active != null && store.Settings.RestoreOnLaunch)
            {
                ShowInTaskbar = false;
                Opacity = 0;
            }
            fullscreenMonitor = new FullscreenMonitor(busy => {
                fullscreenBusy = busy;
                Refresh();
            });
            audioEngine = new AudioEngine(Dispatcher, frame => {
                preview.SendAudio(frame);
                desktop.SendAudio(frame);
            });
            mediaEngine = new MediaEngine(info => {
                lastMedia = info ?? MediaTelemetry.Empty;
                preview.SendMedia(lastMedia);
                desktop.SendMedia(lastMedia);
            });
            SourceInitialized += (o, e) => {
                Listen();
                WindowTheme.ApplyDarkTitleBar(this);
            };
            Loaded += (o, e) => {
                // A previous process may have exited while the workstation was
                // locked, leaving our secure screensaver armed. Starting the
                // editor happens on an unlocked desktop, so release it here.
                LockScreenManager.Shared.OnSessionUnlocked();
                bool restored = false;
                if (active != null && store.Settings.RestoreOnLaunch)
                {
                    try { Mount(active); restored = true; }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, ex.GetBaseException().Message, "Luminous",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                if (backgroundLaunch && restored)
                {
                    Hide();
                    Opacity = 1;
                    ShowInTaskbar = true;
                }
                else if (backgroundLaunch)
                {
                    Opacity = 1;
                    ShowInTaskbar = true;
                }
                Refresh();
            };
            Closing += (o, e) => {
                if (!exiting) { e.Cancel = true; Hide(); }
            };
            StateChanged += (o, e) => Refresh();
            IsVisibleChanged += (o, e) => Refresh();
            reconnect.Interval = TimeSpan.FromSeconds(2);
            reconnect.Tick += (o, e) => Reconnect();
            statusNoticeTimer.Tick += (o, e) => {
                statusNoticeTimer.Stop();
                statusNotice = null;
                Refresh();
            };
            visibilityWatch.Interval = TimeSpan.FromMilliseconds(650);
            visibilityWatch.Tick += (o, e) => {
                bool covered = WindowTheme.IsCoveredByForeground(this);
                if (covered != previewCovered)
                {
                    previewCovered = covered;
                    Refresh();
                }
                // The WebView2 composition proxy may be created after the host
                // is mounted or recreated by the runtime. Keep it click-through.
                WebViewInput.EnsurePassThrough();
            };
            visibilityWatch.Start();
            SetupTray();
        }

        void SetupTray()
        {
            // The redesigned tray menu is opened by a primary click. Do not
            // assign a ContextMenuStrip, otherwise Windows also opens the old
            // WinForms menu on right click.
            tray.ContextMenuStrip = null;
            tray.Text = "Luminous · 流光壁纸";
            tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
            tray.MouseUp += (o, e) => {
                if (e.Button == Forms.MouseButtons.Left) ShowTrayMenu();
            };
            tray.Visible = true;
        }

        void ShowTrayMenu()
        {
            if (trayMenu != null)
            {
                CloseTrayMenu();
                return;
            }

            bool attached = desktop.Attached && store.Active != null;
            bool running = attached && !store.Paused;
            string status = !attached ? "未应用" : store.Paused ? "已暂停" : "运行中";
            string lockName = LockScreenManager.Shared.CurrentName;
            if (!string.IsNullOrEmpty(lockName) && LockScreenManager.Shared.IsDynamicLockScreen)
                lockName += "（动态）";
            bool canSetDesktopLock = store.Active != null;
            bool canRestoreLock = LockScreenManager.Shared.CanRestore;
            TrayMenu menu = null;
            menu = new TrayMenu(running, store.Paused, attached, status,
                lockName, canSetDesktopLock, canRestoreLock,
                () => Run(Reveal),
                () => Run(OpenSettings),
                () => Run(Toggle),
                () => Run(Stop),
                () => Run(SetActiveDesktopAsLockScreen),
                () => Run(PickImageForLockScreen),
                () => Run(RestoreOriginalLockScreen),
                () => { exiting = true; Close(); });
            trayMenu = menu;
            menu.Closed += (o, e) => { if (ReferenceEquals(trayMenu, menu)) trayMenu = null; };
            try { menu.ShowNearCursor(); }
            catch (Exception ex)
            {
                if (ReferenceEquals(trayMenu, menu)) trayMenu = null;
                try { menu.Close(); } catch (Exception) { }
                Diag.Log("tray", "Menu failed: " + ex);
            }
        }

        void CloseTrayMenu()
        {
            TrayMenu menu = trayMenu;
            trayMenu = null;
            if (menu == null) return;
            try { menu.Close(); } catch (Exception) { }
        }

        void Reveal()
        {
            Opacity = 1;
            ShowInTaskbar = true;
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        void BuildCards()
        {
            var cards = Get<WrapPanel>("Cards");
            cards.Children.Clear();
            tiles.Clear();
            selectionMarks.Clear();
            dropLines.Clear();
            Get<TextBlock>("LibraryMeta").Text =
                (builtins.Count + store.Saved.Count) + " 款壁纸  ·  我的 " + store.Saved.Count;
            var cardStyle = (Style)root.FindResource("CardButton");
            foreach (var item in OrderedLibrary())
            {
                var body = new StackPanel { Width = 156 };
                var image = new CenterFillImage { Width = 156, Height = 98, Tag = "card:" + item.FileName };
                image.Clip = new RectangleGeometry(new Rect(0, 0, 156, 98), 9, 9);
                try { image.Source = item.Picture(640); }
                catch (Exception) { image.ToolTip = "图片读取失败"; }
                body.Children.Add(image);
                var caption = new Grid { Margin = new Thickness(2, 7, 2, 0) };
                caption.Children.Add(new TextBlock { Text = item.Name, FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold, Foreground = TextPrimary,
                    Margin = new Thickness(0, 0, 42, 0), TextTrimming = TextTrimming.CharacterEllipsis });
                bool isBuiltin = builtins.Contains(item);
                bool pinned = IsPinned(item);
                string builtinBadge = (item.Name != null && item.Name.StartsWith("摸鱼")) ? "摸鱼" : "旗舰";
                string badge = item.Video ? "视频" : item.Package ? "场景包" : item.VivifiedPhoto ? "活体" : item.Web ? (isBuiltin ? builtinBadge : "HTML") : Effects[item.Effect];
                caption.Children.Add(new TextBlock { Text = badge, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                    Foreground = item.Dynamic ? Mint : StaticDot, HorizontalAlignment = HorizontalAlignment.Right });
                body.Children.Add(caption);
                var button = new Button { Height = 144, Content = body, ToolTip = item.Name, Style = cardStyle };
                Point dragStart = new Point();
                bool dragArmed = false, suppressClick = false;
                button.Click += (o, e) => {
                    if (suppressClick) { suppressClick = false; return; }
                    Run(() => Select(item));
                };
                button.PreviewMouseLeftButtonDown += (o, e) => {
                    if (e.LeftButton == MouseButtonState.Pressed)
                    {
                        dragStart = e.GetPosition(button);
                        dragArmed = true;
                    }
                };
                button.PreviewMouseLeftButtonUp += (o, e) => { dragArmed = false; };
                button.PreviewMouseMove += (o, e) => {
                    if (!dragArmed || e.LeftButton != MouseButtonState.Pressed) return;
                    Point p = e.GetPosition(button);
                    if (Math.Abs(p.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                        && Math.Abs(p.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                    dragArmed = false;
                    suppressClick = true;
                    var clearClick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                    clearClick.Tick += (s, args) => { clearClick.Stop(); suppressClick = false; };
                    DragDrop.DoDragDrop(button, new DataObject(WallpaperDragFormat, item), DragDropEffects.Move);
                    clearClick.Stop();
                    clearClick.Start();
                    e.Handled = true;
                };
                button.PreviewMouseRightButtonUp += (o, e) => {
                    e.Handled = true;
                    ShowWallpaperMenu(item, button, e);
                };
                var mark = new Border {
                    Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Mint,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 8, 8, 0), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
                    Child = new TextBlock {
                        Text = "✓", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = InkBrush,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                var layer = new Grid();
                layer.Children.Add(button);
                layer.Children.Add(mark);
                if (pinned)
                {
                    layer.Children.Add(new Border {
                        Height = 20, CornerRadius = new CornerRadius(10),
                        Background = new SolidColorBrush(Color.FromArgb(220, 12, 36, 37)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(170, 92, 196, 179)),
                        BorderThickness = new Thickness(1), Padding = new Thickness(7, 0, 7, 0),
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(8, 8, 0, 0), IsHitTestVisible = false,
                        Child = new TextBlock {
                            Text = "置顶", FontSize = 10.5, FontWeight = FontWeights.SemiBold,
                            Foreground = Mint, VerticalAlignment = VerticalAlignment.Center
                        }
                    });
                }
                var dropLine = new Border {
                    Height = 3, CornerRadius = new CornerRadius(1.5), Background = Mint,
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(8, 3, 8, 0), Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false
                };
                Panel.SetZIndex(dropLine, 30);
                layer.Children.Add(dropLine);
                dropLines[item] = dropLine;
                var tile = new Border { Tag = item, Width = 172, Height = 148, Child = layer,
                    CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2),
                    BorderBrush = Brushes.Transparent, Margin = new Thickness(6), AllowDrop = true };
                tile.DragOver += (o, e) => {
                    var dragged = e.Data.GetData(WallpaperDragFormat) as Scene;
                    bool allowed = dragged != null && !ReferenceEquals(dragged, item)
                        && IsPinned(dragged) == IsPinned(item);
                    if (!allowed)
                    {
                        e.Effects = DragDropEffects.None;
                        HideDropLines();
                        e.Handled = true;
                        return;
                    }
                    e.Effects = DragDropEffects.Move;
                    HideDropLines();
                    Point p = e.GetPosition(button);
                    bool after = p.Y > button.ActualHeight / 2;
                    dropLine.VerticalAlignment = after ? VerticalAlignment.Bottom : VerticalAlignment.Top;
                    dropLine.Margin = after ? new Thickness(8, 0, 8, 3) : new Thickness(8, 3, 8, 0);
                    dropLine.Visibility = Visibility.Visible;
                    e.Handled = true;
                };
                tile.DragLeave += (o, e) => { dropLine.Visibility = Visibility.Collapsed; };
                tile.Drop += (o, e) => {
                    var dragged = e.Data.GetData(WallpaperDragFormat) as Scene;
                    Point p = e.GetPosition(button);
                    bool after = p.Y > button.ActualHeight / 2;
                    HideDropLines();
                    e.Handled = true;
                    if (dragged == null || ReferenceEquals(dragged, item)
                        || IsPinned(dragged) != IsPinned(item)) return;
                    Run(() => Reorder(dragged, item, after));
                };
                tiles.Add(tile);
                selectionMarks[item] = mark;
                cards.Children.Add(tile);
            }
        }

        bool IsPinned(Scene item)
        {
            if (item == null) return false;
            if (string.IsNullOrEmpty(item.Id))
                return store.PinnedBuiltins != null && store.PinnedBuiltins.Contains(item.FileName);
            return item.Pinned;
        }

        string SceneKey(Scene item)
        {
            return string.IsNullOrEmpty(item.Id) ? "b:" + item.FileName : "s:" + item.Id;
        }

        Dictionary<string, Scene> LibraryMap()
        {
            var map = new Dictionary<string, Scene>(StringComparer.Ordinal);
            foreach (var item in builtins) map[SceneKey(item)] = item;
            foreach (var item in store.Saved)
            {
                if (string.IsNullOrEmpty(item.Id)) item.Id = Guid.NewGuid().ToString("N");
                map[SceneKey(item)] = item;
            }
            return map;
        }

        void EnsureOrder(Dictionary<string, Scene> map)
        {
            var keys = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in store.Order ?? new List<string>())
                if (map.ContainsKey(key) && seen.Add(key)) keys.Add(key);

            var pinnedFiles = store.PinnedBuiltins ?? new List<string>();
            var builtinSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fallback = new List<Scene>();
            fallback.AddRange(store.Saved.Where(s => s.Pinned));
            foreach (string file in pinnedFiles)
            {
                if (string.IsNullOrEmpty(file) || !builtinSeen.Add(file)) continue;
                var scene = builtins.Find(b => string.Equals(b.FileName, file, StringComparison.OrdinalIgnoreCase));
                if (scene != null) fallback.Add(scene);
            }
            var pinnedSet = new HashSet<string>(pinnedFiles, StringComparer.OrdinalIgnoreCase);
            fallback.AddRange(builtins.Where(b => !pinnedSet.Contains(b.FileName)));
            fallback.AddRange(store.Saved.Where(s => !s.Pinned));
            foreach (var scene in fallback)
            {
                string key = SceneKey(scene);
                if (seen.Add(key)) keys.Add(key);
            }

            var pinnedKeys = new List<string>();
            var unpinnedKeys = new List<string>();
            foreach (string key in keys)
            {
                Scene scene;
                if (!map.TryGetValue(key, out scene)) continue;
                if (IsPinned(scene)) pinnedKeys.Add(key); else unpinnedKeys.Add(key);
            }

            if (store.PinnedOrder == null)
            {
                // Legacy data only stored a single display order. Seed the pin
                // order from it, then put each pinned key back at the closest
                // remembered base position so unpinning falls back naturally.
                var rebuilt = new List<string>(unpinnedKeys);
                foreach (string key in pinnedKeys)
                {
                    Scene scene;
                    if (!map.TryGetValue(key, out scene)) continue;
                    if (!string.IsNullOrEmpty(scene.Id))
                    {
                        rebuilt.Add(key);
                        continue;
                    }
                    int originalIndex = builtins.FindIndex(b =>
                        string.Equals(b.FileName, scene.FileName, StringComparison.OrdinalIgnoreCase));
                    int insertAt = rebuilt.Count;
                    for (int i = 0; i < rebuilt.Count; i++)
                    {
                        Scene other;
                        if (!map.TryGetValue(rebuilt[i], out other) || IsPinned(other)) continue;
                        if (!string.IsNullOrEmpty(other.Id)) { insertAt = i; break; }
                        int otherIndex = builtins.FindIndex(b =>
                            string.Equals(b.FileName, other.FileName, StringComparison.OrdinalIgnoreCase));
                        if (otherIndex > originalIndex) { insertAt = i; break; }
                    }
                    rebuilt.Insert(insertAt, key);
                }
                store.Order = rebuilt;
                store.PinnedOrder = pinnedKeys;
            }
            else
            {
                var pinOrder = new List<string>();
                var pinSeen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string key in store.PinnedOrder)
                {
                    Scene scene;
                    if (map.TryGetValue(key, out scene) && IsPinned(scene) && pinSeen.Add(key))
                        pinOrder.Add(key);
                }
                foreach (string key in pinnedKeys)
                    if (pinSeen.Add(key)) pinOrder.Add(key);

                var order = new List<string>();
                var orderSeen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string key in store.Order ?? new List<string>())
                    if (map.ContainsKey(key) && orderSeen.Add(key)) order.Add(key);
                foreach (string key in keys)
                    if (orderSeen.Add(key)) order.Add(key);
                store.PinnedOrder = pinOrder;
                store.Order = order;
            }
        }

        List<Scene> OrderedLibrary()
        {
            var map = LibraryMap();
            EnsureOrder(map);
            var list = new List<Scene>();
            var added = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in store.PinnedOrder ?? new List<string>())
            {
                Scene scene;
                if (map.TryGetValue(key, out scene) && IsPinned(scene) && added.Add(key)) list.Add(scene);
            }
            foreach (string key in store.Order)
            {
                Scene scene;
                if (map.TryGetValue(key, out scene) && !IsPinned(scene) && added.Add(key)) list.Add(scene);
            }
            return list;
        }

        void Select(Scene item, Scene initial = null)
        {
            var scene = initial ?? item;
            var image = scene.Picture(2560);
            bool keepLiveSchema = schemaFromPage && draft != null && draft.Dynamic && draft.FileName == scene.FileName;
            selected = item;
            draft = scene.Copy();
            pins.Selected = 0;
            tab = draft.Dynamic ? 0 : 1;
            if (!keepLiveSchema)
            {
                currentSchema = draft.Dynamic ? SceneSchema.UniversalDefault() : new SceneSchema();
                schemaFromPage = false;
            }
            Get<TextBlock>("Title").Text = draft.Name;
            ApplySelectionVisual(true);
            preview.Render(draft, image);
            Tools();
            Refresh();
        }

        void ApplySelectionVisual(bool bringIntoView)
        {
            foreach (var tile in tiles)
            {
                bool active = ReferenceEquals(tile.Tag, selected);
                tile.BorderBrush = active ? Mint : Brushes.Transparent;
                Border mark;
                if (selectionMarks.TryGetValue((Scene)tile.Tag, out mark))
                    mark.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                if (active && bringIntoView) tile.BringIntoView();
            }
        }

        void HideDropLines()
        {
            foreach (var line in dropLines.Values) line.Visibility = Visibility.Collapsed;
        }

        void SyncTitleMeta()
        {
            if (draft == null) return;
            string kind = selected != null && builtins.Contains(selected) ? "内置精选" : "我的壁纸";
            string nature = draft.Video ? "视频" : draft.Package ? "场景包"
                : draft.VivifiedPhoto ? "2.5D 活体" : draft.Dynamic ? "动态" : "静态";
            Get<TextBlock>("TitleMeta").Text = kind + "  ·  " + nature;
            Get<System.Windows.Shapes.Ellipse>("TitleDot").Fill = draft.Dynamic ? Mint : StaticDot;
        }

        void RebuildSchemaPanel()
        {
            var panel = Get<StackPanel>("SchemaPanel");
            panel.Children.Clear();
            if (draft == null || !draft.Dynamic || currentSchema == null || currentSchema.Controls.Count == 0)
            {
                bool vivified = draft != null && draft.VivifiedPhoto;
                bool staticPhoto = draft != null && draft.StaticPhoto && !vivified;
                var card = new Border {
                    Background = CardBg,
                    BorderBrush = Stroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 11, 14, 11),
                    Margin = new Thickness(0, 2, 0, 0)
                };
                var info = new StackPanel();
                string title = vivified ? "2.5D 活体画境已开启"
                    : staticPhoto ? "让这张照片动起来" : "此壁纸没有专属场景选项";
                string body = vivified ? "专属场景选项载入后可继续细调；也可以先切回静态图片模式。"
                    : staticPhoto ? "加入 2.5D 景深视差、玻璃雨滴、丁达尔光束与景深时钟，让静态画面拥有呼吸感。"
                    : "可以继续在「动效」「鼠标」和「光照」中调整画面气质。";
                info.Children.Add(new TextBlock {
                    Text = title,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (vivified || staticPhoto) ? Mint : TextPrimary
                });
                info.Children.Add(new TextBlock {
                    Text = body,
                    FontSize = 12,
                    Foreground = Muted,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 19,
                    Margin = new Thickness(0, 6, 0, 0)
                });
                if (staticPhoto)
                {
                    var vivBtn = new Button {
                        Content = "开启 2.5D 活体画境",
                        Width = 176,
                        Height = 30,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 10, 0, 0),
                        Padding = new Thickness(0),
                        Background = Mint,
                        BorderBrush = Mint,
                        Foreground = InkBrush,
                        FontSize = 12
                    };
                    vivBtn.Click += (o, e) => EnableVivify();
                    info.Children.Add(vivBtn);
                }
                else if (vivified)
                {
                    var backBtn = new Button {
                        Content = "切回静态图片模式",
                        Width = 148,
                        Height = 28,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 8, 0, 0),
                        Padding = new Thickness(0),
                        Background = Gray,
                        BorderBrush = Stroke,
                        Foreground = TextPrimary,
                        FontSize = 12
                    };
                    backBtn.Click += (o, e) => DisableVivify();
                    info.Children.Add(backBtn);
                }
                card.Child = info;
                panel.Children.Add(card);
                return;
            }

            foreach (var ctrl in currentSchema.Controls)
            {
                var c = ctrl;
                string currentVal = draft.GetProp(c.Id, c.DefaultValue ?? "0");

                if (c.Type == "toggle")
                {
                    var row = new Grid { Margin = new Thickness(0, 4, 0, 6) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
                    row.Children.Add(new TextBlock {
                        Text = c.Label,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = Muted,
                        FontSize = 13
                    });
                    bool on = currentVal == "1" || string.Equals(currentVal, "true", StringComparison.OrdinalIgnoreCase);
                    var btn = new Button {
                        Content = on ? "已开启" : "已关闭",
                        Height = 30,
                        FontSize = 12,
                        Background = on ? Mint : Gray,
                        BorderBrush = on ? Mint : Stroke,
                        Foreground = on ? InkBrush : TextPrimary
                    };
                    Grid.SetColumn(btn, 1);
                    btn.Click += (o, e) => {
                        string value = draft.GetProp(c.Id, c.DefaultValue ?? "0");
                        bool isOn = value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                        string nextVal = isOn ? "0" : "1";
                        draft.SetProp(c.Id, nextVal);
                        btn.Content = !isOn ? "已开启" : "已关闭";
                        btn.Background = !isOn ? Mint : Gray;
                        btn.BorderBrush = !isOn ? Mint : Stroke;
                        btn.Foreground = !isOn ? InkBrush : TextPrimary;
                        preview.SetSceneProps(draft.Props);
                        SyncApplyState();
                    };
                    row.Children.Add(btn);
                    panel.Children.Add(row);
                }
                else if (c.Type == "select")
                {
                    var row = new Grid { Margin = new Thickness(0, 4, 0, 6) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.Children.Add(new TextBlock {
                        Text = c.Label,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = Muted,
                        FontSize = 13
                    });
                    var opts = c.Options != null && c.Options.Count > 0 ? c.Options : new List<string>(new[] { "默认" });
                    var grid = new UniformGrid { Rows = 1, Columns = opts.Count, Margin = new Thickness(-3, 0, -3, 0) };
                    Grid.SetColumn(grid, 1);
                    int activeIdx;
                    if (!int.TryParse(currentVal, out activeIdx) || activeIdx < 0 || activeIdx >= opts.Count) activeIdx = 0;
                    var groupButtons = new List<Button>();
                    for (int i = 0; i < opts.Count; i++)
                    {
                        int idx = i;
                        var b = new Button {
                            Content = opts[i],
                            Height = 30,
                            FontSize = 12,
                            Margin = new Thickness(3, 0, 3, 0),
                            Background = idx == activeIdx ? Mint : Gray,
                            BorderBrush = idx == activeIdx ? Mint : Stroke,
                            Foreground = idx == activeIdx ? InkBrush : TextPrimary
                        };
                        b.Click += (o, e) => {
                            draft.SetProp(c.Id, idx.ToString());
                            for (int k = 0; k < groupButtons.Count; k++)
                            {
                                groupButtons[k].Background = k == idx ? Mint : Gray;
                                groupButtons[k].BorderBrush = k == idx ? Mint : Stroke;
                                groupButtons[k].Foreground = k == idx ? InkBrush : TextPrimary;
                            }
                            preview.SetSceneProps(draft.Props);
                            SyncApplyState();
                        };
                        groupButtons.Add(b);
                        grid.Children.Add(b);
                    }
                    row.Children.Add(grid);
                    panel.Children.Add(row);
                }
                else if (c.Type == "slider")
                {
                    var row = new Grid { Margin = new Thickness(0, 4, 0, 6) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
                    row.Children.Add(new TextBlock {
                        Text = c.Label,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = Muted,
                        FontSize = 13
                    });
                    int minV = c.Min;
                    int maxV = c.Max > c.Min ? c.Max : c.Min + 100;
                    int val;
                    if (!int.TryParse(currentVal, out val)) val = minV;
                    if (val < minV) val = minV;
                    if (val > maxV) val = maxV;
                    var valueText = new TextBlock {
                        Text = val + "%",
                        VerticalAlignment = VerticalAlignment.Center,
                        TextAlignment = TextAlignment.Right,
                        FontSize = 12.5,
                        FontFamily = new FontFamily("Bahnschrift"),
                        Foreground = TextPrimary
                    };
                    Grid.SetColumn(valueText, 2);
                    var slider = new Slider {
                        Minimum = minV,
                        Maximum = maxV,
                        TickFrequency = 1,
                        Value = val,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(slider, 1);
                    slider.ValueChanged += (o, e) => {
                        int v = (int)Math.Round(slider.Value);
                        valueText.Text = v + "%";
                        draft.SetProp(c.Id, v.ToString());
                        preview.SetSceneProps(draft.Props);
                        SyncApplyState();
                    };
                    row.Children.Add(slider);
                    row.Children.Add(valueText);
                    panel.Children.Add(row);
                }
            }
            if (draft != null && draft.VivifiedPhoto)
            {
                var backBtn = new Button {
                    Content = "切回静态图片模式",
                    Width = 148,
                    Height = 28,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 6, 0, 4),
                    Padding = new Thickness(0),
                    Background = Gray,
                    BorderBrush = Stroke,
                    Foreground = TextPrimary,
                    FontSize = 12
                };
                backBtn.Click += (o, e) => DisableVivify();
                panel.Children.Add(backBtn);
            }
        }

        void EnableVivify()
        {
            draft.Vivify = true;
            currentSchema = new SceneSchema();
            schemaFromPage = false;
            tab = 0;
            preview.Render(draft, null);
            Tools();
            Refresh();
        }

        void DisableVivify()
        {
            draft.Vivify = false;
            currentSchema = new SceneSchema();
            schemaFromPage = false;
            preview.Render(draft, draft.Picture(2560));
            Tools();
            Refresh();
        }

        void UpdateInspectorCopy()
        {
            string title = tab == 0 ? "场景选项" : tab == 1 ? "氛围动效"
                : tab == 2 ? "鼠标交互" : "光照氛围";
            Get<TextBlock>("PanelTitle").Text = title;
        }

        void ScheduleWorkspaceFit()
        {
            if (workspaceFitQueued) return;
            workspaceFitQueued = true;
            Dispatcher.BeginInvoke(new Action(() => {
                workspaceFitQueued = false;
                FitWorkspace();
            }), DispatcherPriority.Loaded);
        }

        void LayoutSidebar(Grid content, double windowWidth)
        {
            if (windowWidth <= 0) return;
            // A card column occupies 172 + 12 = 184 px. Quantize the sidebar
            // to whole columns so a wide window shows more cards instead of
            // leaving a partial empty column beside the library.
            int columns = Math.Max(2, (int)Math.Floor((windowWidth * .42 - 34) / 184));
            double width = 34 + 184 * columns;
            while (columns > 1 && windowWidth - width < 520)
            {
                columns--;
                width = 34 + 184 * columns;
            }
            content.ColumnDefinitions[0].MinWidth = 0;
            content.ColumnDefinitions[0].Width = new GridLength(width, GridUnitType.Pixel);
        }

        void PlacePreviewHost()
        {
            if (previewFullscreen || previewHost == null || previewSlot == null || previewStage == null) return;
            if (previewSlot.ActualWidth < 2 || previewSlot.ActualHeight < 2) return;
            double width = Math.Max(1, previewSlot.ActualWidth - 4);
            double height = Math.Max(1, previewSlot.ActualHeight - 4);
            Point origin = previewSlot.TranslatePoint(new Point(2, 2), previewStage);
            bool moved = double.IsNaN(previewHost.Width)
                || Math.Abs(previewHost.Width - width) > .5
                || Math.Abs(previewHost.Height - height) > .5
                || Math.Abs(previewHost.Margin.Left - origin.X) > .5
                || Math.Abs(previewHost.Margin.Top - origin.Y) > .5;
            if (!moved) return;
            previewHost.HorizontalAlignment = HorizontalAlignment.Left;
            previewHost.VerticalAlignment = VerticalAlignment.Top;
            previewHost.Width = width;
            previewHost.Height = height;
            previewHost.Margin = new Thickness(origin.X, origin.Y, 0, 0);
            previewHost.Clip = new RectangleGeometry(new Rect(0, 0, width, height), 15, 15);
        }

        void SetPreviewFullscreen(bool on)
        {
            if (previewFullscreen == on || draft == null) return;
            previewFullscreen = on;
            var fullscreenButton = Get<Button>("FullscreenPreviewButton");
            var chrome = Get<Border>("PreviewChrome");
            var exitButton = Get<Button>("ExitPreviewButton");
            if (on)
            {
                preview.EditingLights = false;
                pins.Visibility = Visibility.Collapsed;
                Get<TextBlock>("PreviewChromeTitle").Text = "正在预览  ·  " + draft.Name;
                headerBar.IsEnabled = false;
                contentGrid.IsEnabled = false;
                fullscreenButton.Visibility = Visibility.Collapsed;
                chrome.Visibility = Visibility.Visible;
                previewHost.HorizontalAlignment = HorizontalAlignment.Stretch;
                previewHost.VerticalAlignment = VerticalAlignment.Stretch;
                previewHost.Width = double.NaN;
                previewHost.Height = double.NaN;
                previewHost.Margin = new Thickness(0);
                previewHost.Clip = null;
                exitButton.Focus();
            }
            else
            {
                chrome.Visibility = Visibility.Collapsed;
                fullscreenButton.Visibility = Visibility.Visible;
                headerBar.IsEnabled = true;
                contentGrid.IsEnabled = true;
                previewHost.HorizontalAlignment = HorizontalAlignment.Left;
                previewHost.VerticalAlignment = VerticalAlignment.Top;
                previewHost.Width = double.NaN;
                previewHost.Height = double.NaN;
                previewHost.Clip = null;
                PlacePreviewHost();
                Tools();
                fullscreenButton.Focus();
            }
        }

        double DesiredInspectorHeight()
        {
            if (tab != 0) return 196;
            var schemaScroll = Get<ScrollViewer>("SchemaScroll");
            double content = schemaScroll.ExtentHeight;
            if (content <= 0)
            {
                var schemaPanel = Get<StackPanel>("SchemaPanel");
                double width = Math.Max(120, schemaScroll.ActualWidth - 8);
                schemaPanel.Measure(new Size(width, double.PositiveInfinity));
                content = schemaPanel.DesiredSize.Height;
            }
            // Inspector border (2) + vertical padding (20) + header row (26).
            return Math.Ceiling(content + 48);
        }

        void FitWorkspace()
        {
            var workspace = Get<Grid>("WorkspaceGrid");
            double inner = workspaceFrame.ActualHeight
                - workspaceFrame.BorderThickness.Top - workspaceFrame.BorderThickness.Bottom
                - workspaceFrame.Padding.Top - workspaceFrame.Padding.Bottom;
            double available = inner - 48 - 54;
            if (available <= 0) return;
            double desired = DesiredInspectorHeight();
            // Keep the familiar default/minimum proportions as the lower bound;
            // extra height first makes the inspector fit its menu exactly, then
            // flows back into the preview so no empty strip is left behind.
            double previewMin = Math.Max(184, Math.Min(286, available - 196));
            double inspector = desired + previewMin <= available ? desired : available - previewMin;
            inspector = Math.Round(Math.Max(120, Math.Min(inspector, available - 120)));
            double preview = Math.Max(120, available - inspector);
            workspace.RowDefinitions[0].Height = new GridLength(preview);
            var card = Get<Border>("InspectorCard");
            card.Height = inspector;
            card.VerticalAlignment = VerticalAlignment.Top;
        }

        void Tools()
        {
            changing = true;
            var schemaScroll = Get<ScrollViewer>("SchemaScroll");
            var buttons = Get<UniformGrid>("Effects");
            var bars = Get<Grid>("Bars");
            UpdateInspectorCopy();
            SyncTitleMeta();
            if (tab == 0)
            {
                pins.Visibility = Visibility.Collapsed;
                preview.EditingLights = false;
                schemaScroll.Visibility = Visibility.Visible;
                buttons.Visibility = Visibility.Collapsed;
                bars.Visibility = Visibility.Collapsed;
                RebuildSchemaPanel();
                changing = false;
                Highlight();
                ScheduleWorkspaceFit();
                return;
            }
            int sub = tab - 1;
            schemaScroll.Visibility = Visibility.Collapsed;
            buttons.Visibility = Visibility.Visible;
            bars.Visibility = Visibility.Visible;
            pins.Visibility = sub == 2 ? Visibility.Visible : Visibility.Collapsed;
            preview.EditingLights = sub == 2;
            pins.Show(draft,preview.ImageSource);
            var light = CurrentLight ?? new PointLight();
            buttons.Children.Clear();
            buttons.Columns = sub == 0 ? 6 : 5;
            buttons.Rows = sub == 0 ? 2 : 1;
            buttons.Height = sub == 0 ? 72 : 36;
            foreach (string title in Options[sub])
            {
                var b = new Button { Content = title, Tag = buttons.Children.Count,
                    Height = 30, Margin = new Thickness(4,3,4,3), Padding = new Thickness(0),
                    FontSize = 12, BorderThickness = new Thickness(1) };
                b.IsEnabled = sub != 2 || (int)b.Tag != 0 || CurrentLight != null;
                b.Click += (o,e) => {
                    if (sub == 0) draft.Effect = (int)b.Tag;
                    if (sub == 1) draft.Trail = (int)b.Tag;
                    if (sub == 2)
                    {
                        int tone = (int)b.Tag;
                        if (tone == 0) draft.Points.RemoveAt(pins.Selected);
                        else if (CurrentLight == null) draft.Points.Add(new PointLight { Tone = tone });
                        else CurrentLight.Tone = tone;
                        pins.Changed();
                        return;
                    }
                    Adjust();
                };
                buttons.Children.Add(b);
            }
            bars.Height = sub == 0 ? 72 : 108;
            bars.RowDefinitions[2].Height = sub == 0 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            foreach (UIElement element in bars.Children)
                if (Grid.GetRow(element) == 2) element.Visibility = sub == 0 ? Visibility.Collapsed : Visibility.Visible;
            for (int i=0; i<3; i++) Get<TextBlock>("Label"+i).Text = Captions[sub][i];
            var first = Get<Slider>("Speed");
            var last = Get<Slider>("Light");
            first.IsEnabled = Get<Slider>("Strength").IsEnabled = sub != 2 || CurrentLight != null;
            first.Maximum = sub == 0 ? 200 : 100;
            first.Minimum = sub == 0 ? 25 : 0;
            last.Minimum = 0;
            first.Value = new[] {draft.Speed, draft.TrailSize, light.Power}[sub];
            Get<Slider>("Strength").Value = new[] {draft.Strength, draft.Length, light.Reach}[sub];
            last.Value = sub == 1 ? draft.Depth : draft.Light;
            changing = false;
            Highlight();
            ScheduleWorkspaceFit();
        }

        void Highlight()
        {
            foreach (Button b in Get<UniformGrid>("Tabs").Children)
            {
                bool active = (int)b.Tag == tab;
                b.Background = active ? Mint : Brushes.Transparent;
                b.BorderBrush = active ? Mint : Brushes.Transparent;
                b.Foreground = active ? InkBrush : TextSecondary;
            }
            if (tab == 0)
            {
                SyncApplyState();
                return;
            }
            int sub = tab - 1;
            Get<TextBlock>("Rate").Text = Get<Slider>("Speed").Value + "%";
            Get<TextBlock>("Opacity").Text = Get<Slider>("Strength").Value + "%";
            Get<TextBlock>("Brightness").Text = Get<Slider>("Light").Value + "%";
            int selectedOption = new[] {draft.Effect, draft.Trail, CurrentLight == null ? -1 : CurrentLight.Tone}[sub];
            foreach (Button b in Get<UniformGrid>("Effects").Children)
            {
                bool active = (int)b.Tag == selectedOption;
                b.Background = active ? Mint : Gray;
                b.BorderBrush = active ? Mint : Stroke;
                b.Foreground = active ? InkBrush : TextPrimary;
            }
            SyncApplyState();
        }

        void Adjust()
        {
            if (tab == 0) return;
            int sub = tab - 1;
            int a = (int)Get<Slider>("Speed").Value;
            int b = (int)Get<Slider>("Strength").Value;
            int c = (int)Get<Slider>("Light").Value;
            switch (sub)
            {
                case 0: draft.Speed = a; draft.Strength = b; break;
                case 1: draft.TrailSize = a; draft.Length = b; draft.Depth = c; break;
                case 2:
                    if (CurrentLight != null) { CurrentLight.Power = a; CurrentLight.Reach = b; }
                    draft.Light = c;
                    break;
            }
            Highlight();
            preview.Render(draft, null);
        }

        void Import()
        {
            var picker = new OpenFileDialog {
                Title = "导入本地壁纸（视频 MP4/MOV/WebM、Web 场景包 ZIP、HTML 或图片）",
                Filter = "所有支持的壁纸|*.jpg;*.jpeg;*.png;*.mp4;*.mov;*.webm;*.html;*.htm;*.zip|视频壁纸 (4K60)|*.mp4;*.mov;*.webm|HTML / Web 场景包|*.html;*.htm;*.zip|静态图片|*.jpg;*.jpeg;*.png"
            };
            if (picker.ShowDialog(this) != true) return;
            var item = store.Import(picker.FileName);
            BuildCards();
            Select(item);
        }

        void ImportFolder()
        {
            using (var picker = new Forms.FolderBrowserDialog {
                Description = "选择包含 index.html 入口的 Web 场景包文件夹",
                ShowNewFolderButton = false
            })
            {
                if (picker.ShowDialog() != Forms.DialogResult.OK) return;
                var item = store.Import(picker.SelectedPath);
                BuildCards();
                Select(item);
            }
        }

        void Save()
        {
            string name = SaveWallpaperDialog.Ask(this, (draft.Name ?? "") + " 副本");
            if (name == null) return;
            var item = draft.Copy();
            item.Pinned = false;
            item.Id = Guid.NewGuid().ToString("N");
            item.Name = name;
            store.Saved.Add(item);
            try { store.Write(); }
            catch { store.Saved.Remove(item); throw; }
            BuildCards();
            Select(item);
        }

        void ShowWallpaperMenu(Scene item, Button anchor, MouseButtonEventArgs e)
        {
            CloseWallpaperMenu();
            bool editable = item != null && store.Saved.Contains(item);
            bool isBuiltin = item != null && builtins.Contains(item);
            bool canPin = editable || isBuiltin;
            bool pinned = item != null && IsPinned(item);
            WallpaperMenu menu = null;
            menu = new WallpaperMenu(this, item,
                pinned,
                canPin ? new Action(() => Run(() => TogglePin(item))) : null,
                editable ? new Action(() => Run(() => Rename(item))) : null,
                editable ? new Action(() => Run(() => Delete(item))) : null);
            wallpaperMenu = menu;
            menu.Closed += (o, args) => {
                if (ReferenceEquals(wallpaperMenu, menu)) wallpaperMenu = null;
            };
            try { menu.ShowAt(anchor.PointToScreen(e.GetPosition(anchor))); }
            catch (Exception ex)
            {
                if (ReferenceEquals(wallpaperMenu, menu)) wallpaperMenu = null;
                try { menu.Close(); } catch (Exception) { }
                Diag.Log("ui", "Wallpaper menu failed: " + ex);
            }
        }

        void CloseWallpaperMenu()
        {
            WallpaperMenu menu = wallpaperMenu;
            wallpaperMenu = null;
            if (menu == null) return;
            try { menu.Close(); } catch (Exception) { }
        }

        void Delete(Scene item)
        {
            int index = item == null ? -1 : store.Saved.IndexOf(item);
            if (index < 0) return;
            if (!DeleteWallpaperDialog.Confirm(this, item.Name)) return;
            Scene keep = selected;
            string deleteKey = SceneKey(item);
            var prevOrder = store.Order == null ? null : new List<string>(store.Order);
            var prevPinnedOrder = store.PinnedOrder == null ? null : new List<string>(store.PinnedOrder);
            if (store.Order != null) store.Order.Remove(deleteKey);
            if (store.PinnedOrder != null) store.PinnedOrder.Remove(deleteKey);
            store.Saved.RemoveAt(index);
            try { store.Write(); }
            catch
            {
                store.Saved.Insert(index, item);
                store.Order = prevOrder;
                store.PinnedOrder = prevPinnedOrder;
                throw;
            }
            string file = item.FileName;
            BuildCards();
            Scene next = keep == null || ReferenceEquals(keep, item) ? builtins[0]
                : builtins.Contains(keep) || store.Saved.Contains(keep) ? keep : builtins[0];
            Select(next);
            store.DiscardUnused(file);
        }

        void TogglePin(Scene item)
        {
            if (item == null) return;
            var map = LibraryMap();
            EnsureOrder(map);
            var prevOrder = new List<string>(store.Order ?? new List<string>());
            var prevPinnedOrder = new List<string>(store.PinnedOrder ?? new List<string>());
            int savedIndex = store.Saved.IndexOf(item);
            bool pin;
            List<string> prevBuiltins = null;
            if (savedIndex >= 0)
            {
                pin = !item.Pinned;
                item.Pinned = pin;
            }
            else if (builtins.Contains(item))
            {
                prevBuiltins = new List<string>(store.PinnedBuiltins ?? new List<string>());
                var next = new List<string>(prevBuiltins);
                string file = item.FileName;
                if (next.Remove(file)) pin = false;
                else { next.Insert(0, file); pin = true; }
                store.PinnedBuiltins = next;
            }
            else return;
            string key = SceneKey(item);
            var pinKeys = store.PinnedOrder ?? new List<string>();
            pinKeys.Remove(key);
            if (pin)
            {
                pinKeys.Insert(0, key);
            }
            store.PinnedOrder = pinKeys;
            try { store.Write(); }
            catch
            {
                if (savedIndex >= 0) item.Pinned = !pin;
                else store.PinnedBuiltins = prevBuiltins;
                store.Order = prevOrder;
                store.PinnedOrder = prevPinnedOrder;
                throw;
            }
            BuildCards();
            ApplySelectionVisual(true);
        }

        void Reorder(Scene dragged, Scene target, bool after)
        {
            if (dragged == null || target == null || ReferenceEquals(dragged, target)) return;
            if (IsPinned(dragged) != IsPinned(target)) return;
            var map = LibraryMap();
            EnsureOrder(map);
            string sourceKey = SceneKey(dragged);
            string targetKey = SceneKey(target);
            if (!map.ContainsKey(sourceKey) || !map.ContainsKey(targetKey)) return;
            var prevOrder = new List<string>(store.Order);
            var prevPinnedOrder = new List<string>(store.PinnedOrder);
            bool pinned = IsPinned(dragged);
            var keys = pinned ? store.PinnedOrder : store.Order;
            keys.Remove(sourceKey);
            int targetIndex = keys.IndexOf(targetKey);
            if (targetIndex < 0)
            {
                store.Order = prevOrder;
                store.PinnedOrder = prevPinnedOrder;
                return;
            }
            keys.Insert(after ? targetIndex + 1 : targetIndex, sourceKey);
            try { store.Write(); }
            catch
            {
                store.Order = prevOrder;
                store.PinnedOrder = prevPinnedOrder;
                throw;
            }
            BuildCards();
            ApplySelectionVisual(false);
        }

        void Rename(Scene item)
        {
            int index = item == null ? -1 : store.Saved.IndexOf(item);
            if (index < 0) return;
            string name = RenameWallpaperDialog.Ask(this, item.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            if (string.Equals(name, item.Name, StringComparison.Ordinal)) return;
            string previous = item.Name;
            item.Name = name;
            try { store.Write(); }
            catch { item.Name = previous; throw; }
            if (ReferenceEquals(selected, item) && draft != null)
            {
                draft.Name = name;
                Get<TextBlock>("Title").Text = name;
            }
            BuildCards();
            ApplySelectionVisual(true);
        }

        void ChangeActive(Scene scene, bool paused)
        {
            var previous = store.Active;
            bool oldPause = store.Paused;
            store.Active = scene;
            store.Paused = paused;
            try { store.Write(); }
            catch { store.Active = previous; store.Paused = oldPause; throw; }
        }

        void Mount(Scene scene)
        {
            var oldDesktop = desktop;
            var next = new Desktop();
            next.Mount(scene, scene.Picture(3840), store.Settings);
            next.SendMedia(lastMedia);
            try { ChangeActive(scene, store.Paused); }
            catch { next.Dispose(); throw; }
            desktop = next;
            Refresh();
            if (oldDesktop != null)
            {
                if (oldDesktop.Attached && scene.Dynamic)
                {
                    retiring.Add(oldDesktop);
                    var cleanup = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
                    cleanup.Tick += (o, e) => {
                        cleanup.Stop();
                        retiring.Remove(oldDesktop);
                        try { oldDesktop.Dispose(); }
                        catch (Exception ex) { Diag.Log("desktop", "Retire cleanup failed: " + ex); throw; }
                    };
                    cleanup.Start();
                }
                else
                {
                    oldDesktop.Dispose();
                }
            }
        }

        void OpenSettings()
        {
            if (settingsWindow == null)
            {
                settingsWindow = new SettingsDialog(this, store.Settings, prefs => Run(() => ApplySettings(prefs)));
                settingsWindow.Closed += (o, e) => { settingsWindow = null; };
                settingsWindow.Show();
                return;
            }
            settingsWindow.Load(store.Settings);
            if (!settingsWindow.IsVisible) settingsWindow.Show();
            if (settingsWindow.WindowState == WindowState.Minimized) settingsWindow.WindowState = WindowState.Normal;
            settingsWindow.Activate();
        }

        void ApplySettings(Preferences next)
        {
            var previous = store.Settings;
            bool launchChanged = previous.LaunchAtLogin != next.LaunchAtLogin;
            store.Settings = next.Copy();
            try { store.Write(); }
            catch { store.Settings = previous; throw; }
            if (launchChanged) LaunchAtLogin.SetEnabled(store.Settings.LaunchAtLogin);
            preview.ApplyPreferences(store.Settings);
            desktop.ApplyPreferences(store.Settings);
            Refresh();
        }

        void ApplyWallpaper()
        {
            ApplyCore(store.Settings.SyncLockScreenOnApply);
        }

        void ApplyCore(bool syncLock)
        {
            var previous = store.Active;
            bool paused = store.Paused;
            Scene applied = draft.Copy();
            store.Paused = false;
            try { Mount(applied); }
            catch { store.Paused = paused; throw; }
            if (previous != null) store.DiscardUnused(previous.FileName);
            if (syncLock)
                ApplySceneToLockScreenAsync(applied, true, true, true, "桌面与锁屏已同步");
        }

        void FlashStatus(string text, double seconds)
        {
            statusNoticeToken++;
            statusNotice = text;
            statusNoticeTimer.Stop();
            Refresh();
            if (seconds > 0)
            {
                statusNoticeTimer.Interval = TimeSpan.FromSeconds(seconds);
                statusNoticeTimer.Start();
            }
        }

        bool IsMatchingActive(Scene scene)
        {
            if (scene == null || store.Active == null) return false;
            var active = store.Active;
            if (!string.Equals(active.FileName, scene.FileName, StringComparison.OrdinalIgnoreCase)
                || active.Vivify != scene.Vivify
                || active.Effect != scene.Effect
                || active.Speed != scene.Speed
                || active.Strength != scene.Strength
                || active.Light != scene.Light
                || active.Trail != scene.Trail
                || active.TrailSize != scene.TrailSize
                || active.Length != scene.Length
                || active.Depth != scene.Depth
                || active.Glow != scene.Glow
                || active.Radius != scene.Radius
                || active.Lamp != scene.Lamp
                || !active.PropsEqual(scene))
                return false;
            var a = active.Points ?? new List<PointLight>();
            var b = scene.Points ?? new List<PointLight>();
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i] == null || b[i] == null || !a[i].Matches(b[i])) return false;
            return true;
        }

        void ReportError(Exception ex)
        {
            Diag.Log("lockscreen", "Error: " + ex);
            string msg = ex.GetBaseException().Message;
            if (IsVisible && WindowState != WindowState.Minimized)
                MessageBox.Show(this, msg, "Luminous", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                MessageBox.Show(msg, "Luminous", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        async void ApplySceneToLockScreenAsync(Scene scene, bool matchLiveDesktop, bool matchPreview,
            bool silent, string prefix)
        {
            if (scene == null) return;
            FlashStatus(silent ? "正在同步高清锁屏壁纸…" : "正在生成高清锁屏壁纸…", 0);
            Wallpaper liveView = matchLiveDesktop ? desktop.PrimaryView : null;
            Wallpaper previewView = matchPreview ? preview : null;
            try
            {
                string title = await LockScreenManager.Shared.ApplySceneAsync(scene.Copy(), liveView, previewView);
                if (exiting || title == null) return;
                FlashStatus(prefix + "  ·  " + title
                    + (scene.Dynamic ? "（动态锁屏）" : ""), 3.5);
            }
            catch (Exception ex)
            {
                if (exiting) return;
                statusNotice = null;
                statusNoticeTimer.Stop();
                Refresh();
                if (!silent) ReportError(ex);
            }
        }

        void OpenLockScreenMenu()
        {
            if (lockScreenMenu != null)
            {
                CloseLockScreenMenu();
                return;
            }
            var anchor = Get<Button>("LockScreen");
            string lockName = LockScreenManager.Shared.CurrentName;
            if (!string.IsNullOrEmpty(lockName) && LockScreenManager.Shared.IsDynamicLockScreen)
                lockName += "（动态）";
            LockScreenMenu menu = null;
            menu = new LockScreenMenu(this,
                lockName,
                LockScreenManager.Shared.CanRestore,
                () => Run(SetDraftAsLockScreen),
                () => Run(PickImageForLockScreen),
                () => Run(ApplyToDesktopAndLockScreen),
                () => Run(RestoreOriginalLockScreen));
            lockScreenMenu = menu;
            menu.Closed += (o, e) => { if (ReferenceEquals(lockScreenMenu, menu)) lockScreenMenu = null; };
            try { menu.ShowAbove(anchor); }
            catch (Exception ex)
            {
                if (ReferenceEquals(lockScreenMenu, menu)) lockScreenMenu = null;
                try { menu.Close(); } catch (Exception) { }
                Diag.Log("lockscreen", "LockScreenMenu failed: " + ex);
            }
        }

        void CloseLockScreenMenu()
        {
            LockScreenMenu menu = lockScreenMenu;
            lockScreenMenu = null;
            if (menu == null) return;
            try { menu.Close(); } catch (Exception) { }
        }

        void SetDraftAsLockScreen()
        {
            ApplySceneToLockScreenAsync(draft, IsMatchingActive(draft), true, false, "已更新锁屏");
        }

        void SetActiveDesktopAsLockScreen()
        {
            if (store.Active == null) return;
            ApplySceneToLockScreenAsync(store.Active, true, IsMatchingActive(draft), false, "已更新锁屏");
        }

        void ApplyToDesktopAndLockScreen()
        {
            ApplyCore(false);
            if (store.Active == null) return;
            ApplySceneToLockScreenAsync(store.Active, true, true, false, "桌面与锁屏已更新");
        }

        async void PickImageForLockScreen()
        {
            var picker = new OpenFileDialog {
                Title = "选择任意高清图片作为 Windows 锁屏壁纸（不影响 Luminous 动态桌面）",
                Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.heic;*.heif|所有文件|*.*"
            };
            bool? ok = (IsVisible && WindowState != WindowState.Minimized)
                ? picker.ShowDialog(this)
                : picker.ShowDialog();
            if (ok != true) return;
            FlashStatus("正在更新锁屏壁纸…", 0);
            try
            {
                string label = await LockScreenManager.Shared.ApplyImageFileAsync(picker.FileName, null);
                if (exiting || label == null) return;
                FlashStatus("已更新锁屏  ·  " + label, 3.5);
            }
            catch (Exception ex)
            {
                if (exiting) return;
                statusNotice = null;
                statusNoticeTimer.Stop();
                Refresh();
                ReportError(ex);
            }
        }

        async void RestoreOriginalLockScreen()
        {
            FlashStatus("正在还原原系统锁屏…", 0);
            try
            {
                await LockScreenManager.Shared.RestoreOriginalAsync();
                if (exiting) return;
                FlashStatus("已还原原系统锁屏", 3.5);
            }
            catch (Exception ex)
            {
                if (exiting) return;
                statusNotice = null;
                statusNoticeTimer.Stop();
                Refresh();
                ReportError(ex);
            }
        }

        void Stop()
        {
            var previous = store.Active;
            ChangeActive(null, false);
            reconnect.Stop();
            desktop.Dispose();
            Refresh();
            if (previous != null) store.DiscardUnused(previous.FileName);
        }

        void Toggle()
        {
            if (store.Active == null) return;
            ChangeActive(store.Active, !store.Paused);
            Refresh();
        }

        void SyncApplyState()
        {
            if (draft == null) return;
            bool applied = desktop.Attached && IsMatchingActive(draft);
            Get<System.Windows.Shapes.Ellipse>("ApplyDot").Fill = applied ? Mint : Pending;
            var label = Get<TextBlock>("ApplyState");
            label.Text = applied ? "已应用" : "未应用";
            label.Foreground = applied ? Mint : Pending;
        }

        void Refresh()
        {
            var powerStatus = Forms.SystemInformation.PowerStatus;
            bool onBattery = powerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline;
            float battery = powerStatus.BatteryLifePercent;
            bool lowPower = store.Settings.PauseOnLowPower && onBattery && battery >= 0f && battery <= 0.20f;
            bool focusPause = store.Settings.PauseOnFullscreen && fullscreenBusy;
            bool suspended = screenOff || locked || asleep || lowPower;
            previewCovered = WindowTheme.IsCoveredByForeground(this);
            bool hidePreview = store.Settings.PausePreviewHidden
                && (!IsVisible || WindowState == WindowState.Minimized || previewCovered);
            preview.Pause(suspended || hidePreview);
            desktop.Pause(suspended || focusPause || store.Paused);
            var button = Get<Button>("Toggle");
            button.IsEnabled = desktop.Attached;
            button.Content = store.Paused ? "继续播放" : "暂停播放";
            string mode = store.Paused ? "已暂停" : focusPause ? "专注暂停" : suspended ? "节能暂停" : "桌面";
            string fallbackStatus = store.Active == null ? "当前使用系统壁纸"
                : desktop.Attached ? mode + "  ·  " + store.Active.Name : "桌面未连接，请重新应用";
            Get<TextBlock>("Status").Text = statusNotice ?? fallbackStatus;
            Brush statusBrush = store.Active == null || !desktop.Attached ? IdleDot
                : (store.Paused || focusPause || suspended) ? Pending : Mint;
            Get<System.Windows.Shapes.Ellipse>("StatusDot").Fill = statusBrush;
            if (draft != null) SyncApplyState();

            bool desktopRunning = desktop.Attached && !(suspended || focusPause || store.Paused)
                && store.Active != null && store.Active.Dynamic;
            bool previewRunning = !(suspended || hidePreview) && draft != null && draft.Dynamic;
            bool wantTelemetry = store.Settings.AudioReactive && (desktopRunning || previewRunning);
            if (audioEngine != null) audioEngine.SetActive(wantTelemetry);
            if (mediaEngine != null) mediaEngine.SetActive(wantTelemetry);
        }

        void Listen()
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source.AddHook(WindowMessage);
            var display = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
            power = Desktop.RegisterPowerSettingNotification(source.Handle, ref display, 0);
            SystemEvents.SessionSwitch += SessionChanged;
        }

        void SessionChanged(object sender, SessionSwitchEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() => {
                if (e.Reason == SessionSwitchReason.SessionLock)
                {
                    locked = true;
                    LockScreenManager.Shared.OnSessionLocked();
                }
                if (e.Reason == SessionSwitchReason.SessionUnlock)
                {
                    locked = false;
                    LockScreenManager.Shared.OnSessionUnlocked();
                }
                Refresh();
            }));
        }

        IntPtr WindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int PowerBroadcast = 0x218, DisplayChange = 0x7e;
            if (message == PowerBroadcast)
            {
                long code = wParam.ToInt64();
                if (code == 4) asleep = true;
                if (code == 7 || code == 18) asleep = false;
                if (code == 0x8013 && lParam != IntPtr.Zero && Marshal.ReadInt32(lParam, 16) == 4)
                    screenOff = Marshal.ReadInt32(lParam, 20) == 0;
                Refresh();
            }
            if (message == taskbarCreated || message == DisplayChange)
            {
                attempts = 0;
                reconnect.Stop();
                reconnect.Start();
            }
            return IntPtr.Zero;
        }

        void Reconnect()
        {
            reconnect.Stop();
            if (store.Active == null) return;
            try { Mount(store.Active); }
            catch { if (++attempts < 4) reconnect.Start(); }
            Refresh();
        }

        protected override void OnClosed(EventArgs e)
        {
            reconnect.Stop();
            visibilityWatch.Stop();
            statusNoticeTimer.Stop();
            LockScreenManager.Shared.CancelActive();
            LockScreenManager.Shared.OnSessionUnlocked();
            if (audioEngine != null) audioEngine.Dispose();
            if (mediaEngine != null) mediaEngine.Dispose();
            if (fullscreenMonitor != null) fullscreenMonitor.Dispose();
            if (settingsWindow != null) settingsWindow.Close();
            SystemEvents.SessionSwitch -= SessionChanged;
            if (power != IntPtr.Zero) Desktop.UnregisterPowerSettingNotification(power);
            foreach (var old in retiring) old.Dispose();
            retiring.Clear();
            desktop.Dispose();
            preview.Dispose();
            CloseLockScreenMenu();
            CloseTrayMenu();
            CloseWallpaperMenu();
            tray.Dispose();
            base.OnClosed(e);
        }

        [STAThread]
        public static void Main(string[] args)
        {
            // Luminous.scr runs this same executable with /s. Handle it before
            // the editor's single-instance mutex so the locked-session
            // animation can coexist with the tray editor.
            string invocation = ScreensaverHost.InvocationMode(args);
            if (string.Equals(invocation, "s", StringComparison.OrdinalIgnoreCase))
            {
                ScreensaverHost.Run();
                return;
            }
            if (string.Equals(invocation, "p", StringComparison.OrdinalIgnoreCase))
                return;

            bool background = args != null && args.Any(a => string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase));
            bool first;
            using (var mutex = new Mutex(true, "Local\\LumaWallpaper", out first))
            {
                if (!first)
                {
                    if (!background)
                    {
                        try
                        {
                            using (var signal = EventWaitHandle.OpenExisting("Local\\LuminousShowEditor"))
                                signal.Set();
                        }
                        catch (Exception)
                        {
                            MessageBox.Show("Luminous 正在运行，请左键单击系统托盘图标打开菜单。");
                        }
                    }
                    return;
                }
                try
                {
                    var editor = new Editor(background);
                    var signal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\LuminousShowEditor");
                    var listener = new Thread(() => {
                        while (true)
                        {
                            try { if (!signal.WaitOne()) break; }
                            catch (Exception) { break; }
                            try
                            {
                                editor.Dispatcher.BeginInvoke(new Action(() => {
                                    if (!editor.exiting) editor.Reveal();
                                }));
                            }
                            catch (Exception) { break; }
                        }
                    }) { IsBackground = true, Name = "LuminousActivation" };
                    listener.Start();
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    app.DispatcherUnhandledException += (o, e) =>
                        Diag.Log("app", "DispatcherUnhandledException: " + e.Exception);
                    app.Run(editor);
                    try { signal.Dispose(); } catch (Exception) { }
                }
                catch (Exception ex) { MessageBox.Show(ex.GetBaseException().Message, "Luminous"); }
            }
        }
    }
}
