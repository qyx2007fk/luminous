using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;

namespace Luminous
{
    public sealed class Preferences
    {
        public int Fps = 60;
        public int Quality = 2;
        public bool AudioReactive = true;
        public bool PauseOnFullscreen = true;
        public bool PauseOnLowPower = true;
        public bool PausePreviewHidden = true;
        public bool RestoreOnLaunch = true;
        public bool SyncLockScreenOnApply = false;
        public bool LaunchAtLogin = false;

        public static readonly int[] FpsChoices = { 30, 60, 120 };
        public static readonly string[] FpsLabels = { "30 FPS 省电", "60 FPS 流畅", "120 FPS 高刷" };
        public static readonly string[] QualityLabels = { "省电 0.75×", "均衡 1.0×", "极清 1.5×", "超清 2.0×" };
        public static readonly double[] QualityScales = { 0.75, 1.0, 1.5, 2.0 };

        public int SafeFps()
        {
            for (int i = 0; i < FpsChoices.Length; i++)
                if (FpsChoices[i] == Fps) return Fps;
            return 60;
        }

        public int SafeQuality()
        {
            if (Quality < 0) return 0;
            if (Quality > 3) return 3;
            return Quality;
        }

        public double QualityScale()
        {
            return QualityScales[SafeQuality()];
        }

        public Preferences Copy()
        {
            return (Preferences)MemberwiseClone();
        }
    }

    sealed class SettingsDialog : Window
    {
        static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(15, 19, 27));
        static readonly Brush CardBg = new SolidColorBrush(Color.FromRgb(24, 28, 38));
        static readonly Brush Mint = new SolidColorBrush(Color.FromRgb(117, 232, 204));
        static readonly Brush Gray = new SolidColorBrush(Color.FromRgb(40, 46, 59));

        const string PillStyleXaml =
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
            "<Setter Property='Background' Value='#282E3B'/>" +
            "<Setter Property='Foreground' Value='White'/>" +
            "<Setter Property='Height' Value='34'/>" +
            "<Setter Property='Cursor' Value='Hand'/>" +
            "<Setter Property='FontWeight' Value='SemiBold'/>" +
            "<Setter Property='FontSize' Value='13'/>" +
            "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>" +
            "<Border Background='{TemplateBinding Background}' CornerRadius='8' x:Name='Body'>" +
            "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>" +
            "</Border><ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Body' Property='Opacity' Value='.84'/></Trigger>" +
            "<Trigger Property='IsPressed' Value='True'><Setter TargetName='Body' Property='Opacity' Value='.65'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>";

        Preferences prefs;
        readonly Action<Preferences> onChange;
        readonly List<Button> fpsButtons = new List<Button>();
        readonly List<Button> qualityButtons = new List<Button>();
        CheckBox audioBox;
        CheckBox fullscreenBox;
        CheckBox lowPowerBox;
        CheckBox previewBox;
        CheckBox restoreBox;
        CheckBox syncLockBox;
        CheckBox launchBox;
        bool syncing;

        public SettingsDialog(Window owner, Preferences initial, Action<Preferences> onChange)
        {
            this.prefs = (initial ?? new Preferences()).Copy();
            this.onChange = onChange;

            bool hasVisibleOwner = owner != null && owner.IsVisible && owner.WindowState != WindowState.Minimized;
            if (hasVisibleOwner) Owner = owner;
            Icon = owner != null ? owner.Icon : null;
            Title = "Luminous · 设置";
            Width = 560;
            MaxHeight = Math.Max(520, SystemParameters.WorkArea.Height - 40);
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = !hasVisibleOwner;
            WindowStartupLocation = hasVisibleOwner ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            Background = Ink;
            Foreground = Brushes.White;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 14;
            Resources.Add(typeof(Button), (Style)XamlReader.Parse(PillStyleXaml));

            BuildUI();
            SyncUI();
            SourceInitialized += (o, e) => WindowTheme.ApplyDarkTitleBar(this);
        }

        public void Load(Preferences next)
        {
            if (next == null) return;
            prefs = next.Copy();
            SyncUI();
        }

        static Border Card(UIElement child, double topMargin)
        {
            return new Border {
                Background = CardBg,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 14, 18, 14),
                Margin = new Thickness(0, topMargin, 0, 0),
                Child = child
            };
        }

        static TextBlock SectionTitle(string text, double topMargin)
        {
            return new TextBlock {
                Text = text,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Margin = new Thickness(0, topMargin, 0, 8)
            };
        }

        CheckBox MakeToggle(StackPanel parent, string title, double topMargin)
        {
            var cb = new CheckBox {
                Content = title,
                Foreground = Brushes.White,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, topMargin, 0, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            cb.Checked += (o, e) => ToggleChanged();
            cb.Unchecked += (o, e) => ToggleChanged();
            parent.Children.Add(cb);
            return cb;
        }

        void BuildUI()
        {
            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };

            var header = new Grid { Margin = new Thickness(2, 0, 2, 4) };
            header.Children.Add(new TextBlock {
                Text = "设置",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            });
            root.Children.Add(header);

            // Card 1: Render Performance (FPS & Quality)
            var perf = new StackPanel();
            perf.Children.Add(SectionTitle("目标帧率", 0));
            var fpsGrid = new UniformGrid { Columns = 3, Rows = 1, Margin = new Thickness(-4, 0, -4, 0) };
            for (int i = 0; i < Preferences.FpsChoices.Length; i++)
            {
                int fpsValue = Preferences.FpsChoices[i];
                var b = new Button {
                    Content = Preferences.FpsLabels[i],
                    Tag = fpsValue,
                    Margin = new Thickness(4, 0, 4, 0)
                };
                b.Click += (o, e) => { prefs.Fps = fpsValue; Emit(); };
                fpsGrid.Children.Add(b);
                fpsButtons.Add(b);
            }
            perf.Children.Add(fpsGrid);

            perf.Children.Add(SectionTitle("渲染画质", 14));
            var qualityGrid = new UniformGrid { Columns = 4, Rows = 1, Margin = new Thickness(-4, 0, -4, 0) };
            for (int i = 0; i < Preferences.QualityLabels.Length; i++)
            {
                int qIndex = i;
                var b = new Button {
                    Content = Preferences.QualityLabels[i],
                    Tag = qIndex,
                    Margin = new Thickness(4, 0, 4, 0)
                };
                b.Click += (o, e) => { prefs.Quality = qIndex; Emit(); };
                qualityGrid.Children.Add(b);
                qualityButtons.Add(b);
            }
            perf.Children.Add(qualityGrid);
            root.Children.Add(Card(perf, 14));

            // Card 2: Interactive, Focus, Power & Launch Strategy
            var power = new StackPanel();
            audioBox = MakeToggle(power, "启用系统音频律动与正在播放音乐胶囊", 0);
            fullscreenBox = MakeToggle(power, "全屏应用或游戏时自动暂停壁纸", 10);
            lowPowerBox = MakeToggle(power, "离电且低电量时自动暂停壁纸", 10);
            previewBox = MakeToggle(power, "隐藏或最小化编辑器时暂停预览画面", 10);
            restoreBox = MakeToggle(power, "启动时自动恢复上次应用的桌面壁纸", 10);
            syncLockBox = MakeToggle(power, "应用桌面壁纸时自动同步锁屏壁纸", 10);
            launchBox = MakeToggle(power, "开机登录时在后台自动启动 Luminous", 10);
            root.Children.Add(Card(power, 12));

            // Footer actions
            var footer = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            var reset = new Button { Content = "恢复默认", Width = 96, HorizontalAlignment = HorizontalAlignment.Left };
            reset.Click += (o, e) => { prefs = new Preferences(); Emit(); };
            var done = new Button {
                Content = "完成",
                Width = 96,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = Mint,
                Foreground = Ink,
                IsCancel = true
            };
            done.Click += (o, e) => Close();
            footer.Children.Add(reset);
            footer.Children.Add(done);
            root.Children.Add(footer);

            Content = new ScrollViewer {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = root
            };
        }

        void SyncUI()
        {
            syncing = true;
            int activeFps = prefs.SafeFps();
            foreach (var b in fpsButtons)
            {
                bool active = (int)b.Tag == activeFps;
                b.Background = active ? Mint : Gray;
                b.Foreground = active ? Ink : Brushes.White;
            }
            int activeQuality = prefs.SafeQuality();
            foreach (var b in qualityButtons)
            {
                bool active = (int)b.Tag == activeQuality;
                b.Background = active ? Mint : Gray;
                b.Foreground = active ? Ink : Brushes.White;
            }
            audioBox.IsChecked = prefs.AudioReactive;
            fullscreenBox.IsChecked = prefs.PauseOnFullscreen;
            lowPowerBox.IsChecked = prefs.PauseOnLowPower;
            previewBox.IsChecked = prefs.PausePreviewHidden;
            restoreBox.IsChecked = prefs.RestoreOnLaunch;
            syncLockBox.IsChecked = prefs.SyncLockScreenOnApply;
            launchBox.IsChecked = prefs.LaunchAtLogin;
            syncing = false;
        }

        void ToggleChanged()
        {
            if (syncing) return;
            prefs.AudioReactive = audioBox.IsChecked == true;
            prefs.PauseOnFullscreen = fullscreenBox.IsChecked == true;
            prefs.PauseOnLowPower = lowPowerBox.IsChecked == true;
            prefs.PausePreviewHidden = previewBox.IsChecked == true;
            prefs.RestoreOnLaunch = restoreBox.IsChecked == true;
            prefs.SyncLockScreenOnApply = syncLockBox.IsChecked == true;
            prefs.LaunchAtLogin = launchBox.IsChecked == true;
            Emit();
        }

        void Emit()
        {
            SyncUI();
            if (onChange != null) onChange(prefs.Copy());
        }
    }
}
