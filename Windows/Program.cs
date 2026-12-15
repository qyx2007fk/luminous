using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
        static readonly Brush Mint = new SolidColorBrush(Color.FromRgb(117, 232, 204));
        static readonly Brush Gray = new SolidColorBrush(Color.FromRgb(40, 46, 59));
        readonly List<Scene> builtins = Images.Builtins;
        readonly List<Border> tiles = new List<Border>();
        readonly Grid root;
        readonly Wallpaper preview = new Wallpaper();
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        readonly Forms.ToolStripMenuItem toggle = new Forms.ToolStripMenuItem();
        readonly DispatcherTimer reconnect = new DispatcherTimer();
        readonly int taskbarCreated = Desktop.RegisterWindowMessage("TaskbarCreated");
        IntPtr power;
        Store store;
        Desktop desktop = new Desktop();
        SettingsDialog settingsWindow;
        Scene selected, draft;
        bool changing, locked, asleep, screenOff, exiting;
        int attempts;

        T Get<T>(string name) where T : FrameworkElement
        {
            return (T)root.FindName(name);
        }

        void Run(Action action)
        {
            try { action(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Luminous", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        void On(string name, Action action)
        {
            Get<Button>(name).Click += (o, e) => Run(action);
        }

        public Editor()
        {
            store = Store.Read();
            preview.ApplyPreferences(store.Settings);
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
            var host = Get<Grid>("Preview");
            host.Children.Add(preview);
            host.Children.Add(pins);
            pins.Moved = () => preview.Render(draft,null);
            pins.Changed = () => { preview.Render(draft,null); Tools(); };
            host.SizeChanged += (o, e) => {
                if (host.ActualWidth > 0 && host.ActualHeight > 0)
                    host.Clip = new RectangleGeometry(new Rect(0, 0, host.ActualWidth, host.ActualHeight), 12, 12);
                if (draft != null) pins.Show(draft, preview.ImageSource);
            };
            foreach (string title in new[] {"动效","鼠标","光照"})
            {
                var tabs = Get<UniformGrid>("Tabs");
                var b = new Button { Content = title, Tag = tabs.Children.Count, Margin = new Thickness(4,0,4,0) };
                b.Click += (o,e) => { tab = (int)b.Tag; Tools(); };
                tabs.Children.Add(b);
            }
            foreach (string name in new[] { "Speed", "Strength", "Light" })
                Get<Slider>(name).ValueChanged += (o, e) => { if (!changing) Adjust(); };
            On("Import", Import);
            On("Apply", ApplyWallpaper);
            On("Save", Save);
            On("Reset", () => Select(selected));
            On("Delete", Delete);
            On("Settings", OpenSettings);
            On("Toggle", Toggle);
            BuildCards();
            Scene active = store.Active;
            Scene current = active == null ? null : builtins.Concat(store.Saved)
                .FirstOrDefault(s => s.FileName == active.FileName && s.Name == active.Name);
            Select(builtins[0]);
            if (active != null) Run(() => Select(current ?? builtins[0], active));
            SourceInitialized += (o, e) => Listen();
            Loaded += (o, e) => {
                if (active != null && store.Settings.RestoreOnLaunch) Run(() => Mount(active));
                Refresh();
            };
            Closing += (o, e) => {
                if (!exiting) { e.Cancel = true; Hide(); }
            };
            StateChanged += (o, e) => Refresh();
            IsVisibleChanged += (o, e) => Refresh();
            reconnect.Interval = TimeSpan.FromSeconds(2);
            reconnect.Tick += (o, e) => Reconnect();
            SetupTray();
        }

        void SetupTray()
        {
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开 Luminous", null, (o, e) => Reveal());
            menu.Items.Add("设置…", null, (o, e) => Run(OpenSettings));
            toggle.Click += (o, e) => Run(Toggle);
            menu.Items.Add(toggle);
            menu.Items.Add("恢复系统桌面", null, (o, e) => Run(Stop));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出 Luminous", null, (o, e) => { exiting = true; Close(); });
            tray.ContextMenuStrip = menu;
            tray.Text = "Luminous · 流光壁纸";
            tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
            tray.DoubleClick += (o, e) => Reveal();
            tray.Visible = true;
        }

        void Reveal()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        void BuildCards()
        {
            var cards = Get<WrapPanel>("Cards");
            cards.Children.Clear();
            tiles.Clear();
            foreach (var item in builtins.Concat(store.Saved))
            {
                var body = new StackPanel { Width = 166 };
                var image = new Image { Width = 166, Height = 100, Stretch = Stretch.UniformToFill };
                image.Clip = new RectangleGeometry(new Rect(0, 0, 166, 100), 8, 8);
                try { image.Source = item.Picture(640); }
                catch (Exception) { image.ToolTip = "图片读取失败"; }
                body.Children.Add(image);
                var caption = new Grid { Margin = new Thickness(6, 8, 6, 4) };
                caption.Children.Add(new TextBlock { Text = item.Name, FontSize = 13,
                    Margin = new Thickness(0, 0, 42, 0), TextTrimming = TextTrimming.CharacterEllipsis });
                bool isBuiltin = builtins.Contains(item);
                caption.Children.Add(new TextBlock { Text = item.Web ? (isBuiltin ? "动态" : "HTML") : Effects[item.Effect], FontSize = 12,
                    Foreground = item.Web ? Mint : Brushes.LightSteelBlue, HorizontalAlignment = HorizontalAlignment.Right });
                body.Children.Add(caption);
                var button = new Button { Height = 142, Content = body, ToolTip = item.Name,
                    Background = new SolidColorBrush(Color.FromRgb(24, 28, 38)) };
                button.Click += (o, e) => Run(() => Select(item));
                var tile = new Border { Tag = item, Width = 176, Height = 146, Child = button,
                    CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(2), Margin = new Thickness(7) };
                tiles.Add(tile);
                cards.Children.Add(tile);
            }
        }

        void Select(Scene item, Scene initial = null)
        {
            var scene = initial ?? item;
            var image = scene.Picture(2560);
            selected = item;
            draft = scene.Copy();
            pins.Selected = 0;
            Get<TextBlock>("Title").Text = draft.Name;
            Get<Button>("Delete").Visibility = builtins.Contains(selected) ? Visibility.Hidden : Visibility.Visible;
            foreach (var tile in tiles)
            {
                tile.BorderBrush = tile.Tag == item ? Mint : Brushes.Transparent;
                if (tile.Tag == item) tile.BringIntoView();
            }
            preview.Render(draft, image);
            Tools();
        }

        void Tools()
        {
            changing = true;
            pins.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
            preview.EditingLights = tab == 2;
            pins.Show(draft,preview.ImageSource);
            var light = CurrentLight ?? new PointLight();
            var buttons = Get<UniformGrid>("Effects");
            buttons.Children.Clear();
            buttons.Columns = tab == 0 ? 6 : 5;
            buttons.Rows = tab == 0 ? 2 : 1;
            buttons.Height = tab == 0 ? 72 : 36;
            foreach (string title in Options[tab])
            {
                var b = new Button { Content = title, Tag = buttons.Children.Count,
                    Height = 30, Margin = new Thickness(4,3,4,3) };
                b.IsEnabled = tab != 2 || (int)b.Tag != 0 || CurrentLight != null;
                b.Click += (o,e) => {
                    if (tab == 0) draft.Effect = (int)b.Tag;
                    if (tab == 1) draft.Trail = (int)b.Tag;
                    if (tab == 2)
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
            var bars = Get<Grid>("Bars");
            bars.Height = tab == 0 ? 72 : 108;
            bars.RowDefinitions[2].Height = tab == 0 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            foreach (UIElement element in bars.Children)
                if (Grid.GetRow(element) == 2) element.Visibility = tab == 0 ? Visibility.Collapsed : Visibility.Visible;
            for (int i=0; i<3; i++) Get<TextBlock>("Label"+i).Text = Captions[tab][i];
            var first = Get<Slider>("Speed");
            var last = Get<Slider>("Light");
            first.IsEnabled = Get<Slider>("Strength").IsEnabled = tab != 2 || CurrentLight != null;
            first.Maximum = tab == 0 ? 200 : 100;
            first.Minimum = tab == 0 ? 25 : 0;
            last.Minimum = tab == 2 ? 15 : 0;
            first.Value = new[] {draft.Speed, draft.TrailSize, light.Power}[tab];
            Get<Slider>("Strength").Value = new[] {draft.Strength, draft.Length, light.Reach}[tab];
            last.Value = tab == 1 ? draft.Depth : draft.Light;
            changing = false;
            Highlight();
        }

        void Highlight()
        {
            Get<TextBlock>("Rate").Text = Get<Slider>("Speed").Value + "%";
            Get<TextBlock>("Opacity").Text = Get<Slider>("Strength").Value + "%";
            Get<TextBlock>("Brightness").Text = Get<Slider>("Light").Value + "%";
            int selectedOption = new[] {draft.Effect, draft.Trail, CurrentLight == null ? -1 : CurrentLight.Tone}[tab];
            foreach (string group in new[] {"Tabs", "Effects"})
            {
                foreach (Button b in Get<UniformGrid>(group).Children)
                {
                    bool active = (int)b.Tag == (group == "Tabs" ? tab : selectedOption);
                    b.Background = active ? Mint : Gray;
                    b.Foreground = active ? Brushes.Black : Brushes.White;
                }
            }
        }

        void Adjust()
        {
            int a = (int)Get<Slider>("Speed").Value;
            int b = (int)Get<Slider>("Strength").Value;
            int c = (int)Get<Slider>("Light").Value;
            switch (tab)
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
            var picker = new OpenFileDialog { Title = "图片或自包含 HTML（最大 8 MB，支持 CSS / Canvas / WebGL 动效）", Filter = "本地壁纸|*.jpg;*.jpeg;*.png;*.html;*.htm" };
            if (picker.ShowDialog(this) != true) return;
            var item = store.Import(picker.FileName);
            BuildCards();
            Select(item);
        }

        void Save()
        {
            var item = draft.Copy();
            var input = new TextBox { Text = item.Name + " 副本", MaxLength = 50, Padding = new Thickness(6) };
            var save = new Button { Content = "保存", IsDefault = true, Width = 80, Height = 30,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var stack = new StackPanel { Margin = new Thickness(16) };
            stack.Children.Add(input);
            stack.Children.Add(save);
            var dialog = new Window { Owner = this, Content = stack, Title = "保存到壁纸库",
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
                Width = 340, SizeToContent = SizeToContent.Height };
            save.Click += (o, e) => { dialog.DialogResult = true; };
            dialog.Loaded += (o, e) => { input.Focus(); input.SelectAll(); };
            if (dialog.ShowDialog() != true) return;
            if (input.Text.Trim().Length > 0) item.Name = input.Text.Trim();
            store.Saved.Add(item);
            try { store.Write(); }
            catch { store.Saved.Remove(item); throw; }
            BuildCards();
            Select(item);
        }

        void Delete()
        {
            int index = store.Saved.IndexOf(selected);
            if (index < 0 || MessageBox.Show(this, "从壁纸库删除「" + selected.Name + "」？",
                "Luminous", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            store.Saved.RemoveAt(index);
            try { store.Write(); }
            catch { store.Saved.Insert(index, selected); throw; }
            string file = selected.FileName;
            BuildCards();
            Select(builtins[0]);
            store.DiscardUnused(file);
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
            var next = new Desktop();
            next.Mount(scene, scene.Picture(3840), store.Settings);
            try { ChangeActive(scene, store.Paused); }
            catch { next.Dispose(); throw; }
            desktop.Dispose();
            desktop = next;
            Refresh();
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
            store.Settings = next.Copy();
            try { store.Write(); }
            catch { store.Settings = previous; throw; }
            preview.ApplyPreferences(store.Settings);
            desktop.ApplyPreferences(store.Settings);
            Refresh();
        }

        void ApplyWallpaper()
        {
            var previous = store.Active;
            bool paused = store.Paused;
            store.Paused = false;
            try { Mount(draft.Copy()); }
            catch { store.Paused = paused; throw; }
            if (previous != null) store.DiscardUnused(previous.FileName);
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

        void Refresh()
        {
            var powerStatus = Forms.SystemInformation.PowerStatus;
            bool onBattery = powerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline;
            float battery = powerStatus.BatteryLifePercent;
            bool lowPower = store.Settings.PauseOnLowPower && onBattery && battery >= 0f && battery <= 0.20f;
            bool suspended = screenOff || locked || asleep || lowPower;
            bool hidePreview = store.Settings.PausePreviewHidden && (!IsVisible || WindowState == WindowState.Minimized);
            preview.Pause(suspended || hidePreview);
            desktop.Pause(suspended || store.Paused);
            var button = Get<Button>("Toggle");
            toggle.Enabled = button.IsEnabled = desktop.Attached;
            button.Content = toggle.Text = store.Paused ? "继续播放" : "暂停播放";
            string mode = store.Paused ? "已暂停" : suspended ? "节能暂停" : "桌面";
            Get<TextBlock>("Status").Text = store.Active == null ? "当前使用系统壁纸"
                : desktop.Attached ? mode + "  ·  " + store.Active.Name : "桌面未连接，请重新应用";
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
                if (e.Reason == SessionSwitchReason.SessionLock) locked = true;
                if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false;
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
            if (settingsWindow != null) settingsWindow.Close();
            SystemEvents.SessionSwitch -= SessionChanged;
            if (power != IntPtr.Zero) Desktop.UnregisterPowerSettingNotification(power);
            desktop.Dispose();
            preview.Dispose();
            tray.Dispose();
            base.OnClosed(e);
        }

        [STAThread]
        public static void Main()
        {
            bool first;
            using (var mutex = new Mutex(true, "Local\\LumaWallpaper", out first))
            {
                if (!first) { MessageBox.Show("Luminous 正在运行，请双击系统托盘图标。"); return; }
                try
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    app.Run(new Editor());
                }
                catch (Exception ex) { MessageBox.Show(ex.GetBaseException().Message, "Luminous"); }
            }
        }
    }
}
