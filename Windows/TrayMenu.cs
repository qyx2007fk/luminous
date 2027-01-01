using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Luminous
{
    sealed class TrayPalette
    {
        public Color Surface, Border, Divider, Text, Muted, Icon, Hover, Pressed;
        public Color Accent, AccentText, PillBackground, Danger, DangerHover, DangerPressed;
        public Color Shadow;
        public double ShadowOpacity;

        public static TrayPalette Read()
        {
            return IsSystemLight() ? Light() : Dark();
        }

        public static bool IsSystemLight()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object apps = key.GetValue("AppsUseLightTheme");
                        if (apps != null) return Convert.ToInt32(apps) != 0;
                        object system = key.GetValue("SystemUsesLightTheme");
                        if (system != null) return Convert.ToInt32(system) != 0;
                    }
                }
            }
            catch (Exception) { }
            return true;
        }

        public static TrayPalette Light()
        {
            return new TrayPalette
            {
                Surface = Color.FromRgb(252, 253, 254),
                Border = Color.FromRgb(211, 222, 234),
                Divider = Color.FromRgb(228, 235, 242),
                Text = Color.FromRgb(22, 34, 52),
                Muted = Color.FromRgb(104, 122, 143),
                Icon = Color.FromRgb(82, 105, 128),
                Hover = Color.FromRgb(232, 243, 240),
                Pressed = Color.FromRgb(215, 234, 229),
                Accent = Color.FromRgb(10, 143, 126),
                AccentText = Color.FromRgb(255, 255, 255),
                PillBackground = Color.FromRgb(220, 244, 237),
                Danger = Color.FromRgb(180, 37, 26),
                DangerHover = Color.FromRgb(252, 234, 232),
                DangerPressed = Color.FromRgb(247, 218, 214),
                Shadow = Color.FromRgb(16, 31, 46),
                ShadowOpacity = 0.20
            };
        }

        public static TrayPalette Dark()
        {
            return new TrayPalette
            {
                Surface = Color.FromRgb(19, 26, 38),
                Border = Color.FromRgb(45, 59, 80),
                Divider = Color.FromRgb(39, 51, 70),
                Text = Color.FromRgb(243, 247, 252),
                Muted = Color.FromRgb(144, 162, 185),
                Icon = Color.FromRgb(168, 185, 205),
                Hover = Color.FromRgb(33, 48, 67),
                Pressed = Color.FromRgb(43, 62, 85),
                Accent = Color.FromRgb(109, 232, 205),
                AccentText = Color.FromRgb(13, 27, 24),
                PillBackground = Color.FromRgb(29, 51, 48),
                Danger = Color.FromRgb(255, 138, 130),
                DangerHover = Color.FromRgb(60, 38, 44),
                DangerPressed = Color.FromRgb(77, 46, 54),
                Shadow = Color.FromRgb(0, 0, 0),
                ShadowOpacity = 0.55
            };
        }
    }

    // A small ownerless popup used as the system-tray menu. Keeping it as a
    // WPF window (instead of the stock WinForms ContextMenuStrip) lets the
    // surface, rounded chrome, icons and hover states follow the user's
    // Windows light/dark preference.
    sealed class TrayMenu : Window
    {
        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO
        {
            public uint cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(POINT point, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr window, out RECT rect);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
            int width, int height, uint flags);

        const uint MONITOR_DEFAULTTONEAREST = 2;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint SWP_SHOWWINDOW = 0x0040;

        readonly bool running;
        readonly bool paused;
        readonly bool canToggle;
        readonly string statusText;
        readonly string lockScreenName;
        readonly bool canSetDesktopLock;
        readonly bool canRestoreLock;
        readonly Action openAction;
        readonly Action settingsAction;
        readonly Action toggleAction;
        readonly Action restoreAction;
        readonly Action setDesktopLockAction;
        readonly Action restoreLockAction;
        readonly Action exitAction;
        readonly DispatcherTimer dismissTimer = new DispatcherTimer {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        bool dismissReady, actionTaken;

        public TrayMenu(bool running, bool paused, bool canToggle, string statusText,
            string lockScreenName, bool canSetDesktopLock, bool canRestoreLock,
            Action open, Action settings, Action toggle, Action restore,
            Action setDesktopLock, Action restoreLock, Action exit)
        {
            this.running = running;
            this.paused = paused;
            this.canToggle = canToggle;
            this.statusText = statusText ?? "";
            this.lockScreenName = lockScreenName;
            this.canSetDesktopLock = canSetDesktopLock;
            this.canRestoreLock = canRestoreLock;
            openAction = open;
            settingsAction = settings;
            toggleAction = toggle;
            restoreAction = restore;
            setDesktopLockAction = setDesktopLock;
            restoreLockAction = restoreLock;
            exitAction = exit;

            Title = "Luminous 菜单";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000;
            Top = -10000;
            Opacity = 0;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

            dismissTimer.Tick += (o, e) => {
                dismissTimer.Stop();
                if (!IsActive) Close();
            };
            Deactivated += (o, e) => {
                if (!dismissReady || actionTaken) return;
                dismissTimer.Stop();
                dismissTimer.Start();
            };
            Activated += (o, e) => dismissTimer.Stop();
            PreviewKeyDown += (o, e) => {
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            };
            BuildContent();
        }

        protected override void OnClosed(EventArgs e)
        {
            dismissTimer.Stop();
            base.OnClosed(e);
        }

        void BuildContent()
        {
            TrayPalette p = TrayPalette.Read();
            SolidColorBrush surface = Brush(p.Surface);
            SolidColorBrush border = Brush(p.Border);
            SolidColorBrush divider = Brush(p.Divider);
            SolidColorBrush text = Brush(p.Text);
            SolidColorBrush muted = Brush(p.Muted);
            SolidColorBrush icon = Brush(p.Icon);
            SolidColorBrush hover = Brush(p.Hover);
            SolidColorBrush pressed = Brush(p.Pressed);
            SolidColorBrush accent = Brush(p.Accent);
            SolidColorBrush pillBackground = Brush(p.PillBackground);
            SolidColorBrush danger = Brush(p.Danger);
            SolidColorBrush dangerHover = Brush(p.DangerHover);
            SolidColorBrush dangerPressed = Brush(p.DangerPressed);

            var shadow = new DropShadowEffect {
                Color = p.Shadow,
                ShadowDepth = 4,
                Direction = 270,
                BlurRadius = 20,
                Opacity = p.ShadowOpacity,
                RenderingBias = RenderingBias.Performance
            };
            var frame = new Border {
                Width = 256,
                CornerRadius = new CornerRadius(12),
                Background = surface,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Effect = shadow,
                SnapsToDevicePixels = true
            };
            var stack = new StackPanel { Margin = new Thickness(6) };
            frame.Child = stack;

            var root = new Grid { Margin = new Thickness(22) };
            root.Children.Add(frame);
            Content = root;

            stack.Children.Add(BuildHeader(text, muted, icon, pillBackground, accent));
            stack.Children.Add(BuildDivider(divider, new Thickness(2, 0, 2, 5)));

            Style itemStyle = BuildItemStyle(hover, pressed, accent);
            Style dangerStyle = BuildItemStyle(dangerHover, dangerPressed, danger);
            stack.Children.Add(BuildItem("打开主界面", "home", openAction, itemStyle, text, icon, false, true, null));
            stack.Children.Add(BuildItem("设置", "settings", settingsAction, itemStyle, text, icon, false, false, null));
            stack.Children.Add(BuildDivider(divider, new Thickness(6, 4, 6, 4)));
            stack.Children.Add(BuildItem(paused ? "继续播放" : "暂停播放",
                paused ? "play" : "pause", toggleAction, itemStyle, text, icon, !canToggle, false,
                !canToggle ? "当前没有应用到桌面的壁纸" : null));
            stack.Children.Add(BuildItem("恢复系统桌面", "desktop", restoreAction, itemStyle, text, icon, false, false, null));
            stack.Children.Add(BuildDivider(divider, new Thickness(6, 4, 6, 4)));
            stack.Children.Add(BuildSectionLabel("锁屏壁纸 · " + (string.IsNullOrEmpty(lockScreenName) ? "系统默认" : lockScreenName), muted));
            stack.Children.Add(BuildItem("将当前桌面设为锁屏", "lock", setDesktopLockAction, itemStyle, text, icon,
                !canSetDesktopLock, false, !canSetDesktopLock ? "当前没有应用到桌面的壁纸" : null));
            stack.Children.Add(BuildItem("还原原系统锁屏", "restore", restoreLockAction, itemStyle, text, icon,
                !canRestoreLock, false, !canRestoreLock ? "尚未修改过系统锁屏" : null));
            stack.Children.Add(BuildDivider(divider, new Thickness(6, 4, 6, 4)));
            stack.Children.Add(BuildItem("退出 Luminous", "exit", exitAction, dangerStyle, danger, danger, false, false, null));
        }

        static SolidColorBrush Brush(Color color)
        {
            return new SolidColorBrush(color);
        }

        FrameworkElement BuildHeader(Brush text, Brush muted, Brush icon, Brush pillBackground, Brush accent)
        {
            var grid = new Grid { Margin = new Thickness(8, 6, 8, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var logo = new Image {
                Source = Images.Resource("icon.png", 64),
                Width = 28,
                Height = 28,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            Grid.SetColumn(logo, 0);
            grid.Children.Add(logo);

            var brand = new StackPanel {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 6, 0)
            };
            brand.Children.Add(new TextBlock {
                Text = "Luminous",
                FontFamily = new FontFamily("Segoe UI Semibold"),
                FontSize = 14.5,
                Foreground = text,
                FontWeight = FontWeights.SemiBold
            });
            brand.Children.Add(new TextBlock {
                Text = "流光壁纸",
                FontSize = 9.5,
                Foreground = muted,
                Margin = new Thickness(0)
            });
            Grid.SetColumn(brand, 1);
            grid.Children.Add(brand);

            var pill = new Border {
                Background = pillBackground,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(7, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var pillRow = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new Ellipse {
                Width = 5,
                Height = 5,
                Fill = running ? accent : muted,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            pillRow.Children.Add(dot);
            pillRow.Children.Add(new TextBlock {
                Text = statusText,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = text,
                VerticalAlignment = VerticalAlignment.Center
            });
            pill.Child = pillRow;
            Grid.SetColumn(pill, 2);
            grid.Children.Add(pill);
            return grid;
        }

        internal static Border BuildDivider(Brush brush, Thickness margin)
        {
            return new Border {
                Height = 1,
                Background = brush,
                Margin = margin,
                SnapsToDevicePixels = true
            };
        }

        internal static TextBlock BuildSectionLabel(string text, Brush muted)
        {
            return new TextBlock {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = muted,
                Margin = new Thickness(10, 3, 10, 4),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        internal static Style BuildItemStyle(Brush hover, Brush pressed, Brush focus)
        {
            var style = new Style(typeof(Button));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 34.0));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));

            var template = new ControlTemplate(typeof(Button));
            var body = new FrameworkElementFactory(typeof(Border), "Body");
            body.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            body.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            body.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            body.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            body.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 8, 0));
            body.AppendChild(presenter);
            template.VisualTree = body;

            var isHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            isHover.Setters.Add(TargetBackground("Body", hover));
            template.Triggers.Add(isHover);

            var isFocused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            isFocused.Setters.Add(TargetBackground("Body", hover));
            isFocused.Setters.Add(TargetBorderBrush("Body", focus));
            template.Triggers.Add(isFocused);

            var isPressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
            isPressed.Setters.Add(TargetBackground("Body", pressed));
            template.Triggers.Add(isPressed);

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(TargetBackground("Body", Brushes.Transparent));
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.38));
            template.Triggers.Add(disabled);

            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            return style;
        }

        static Setter TargetBackground(string name, Brush brush)
        {
            var setter = new Setter(Border.BackgroundProperty, brush);
            setter.TargetName = name;
            return setter;
        }

        static Setter TargetBorderBrush(string name, Brush brush)
        {
            var setter = new Setter(Border.BorderBrushProperty, brush);
            setter.TargetName = name;
            return setter;
        }

        Button BuildItem(string label, string glyph, Action action, Style style, Brush foreground, Brush iconBrush,
            bool disabled, bool bold, string disabledTip)
        {
            var button = new Button {
                Style = style,
                IsEnabled = !disabled,
                ToolTip = disabled ? disabledTip : null
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(BuildIcon(glyph, iconBrush));
            var caption = new TextBlock {
                Text = label,
                FontSize = 12.5,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(caption, 1);
            row.Children.Add(caption);
            button.Content = row;
            button.Click += (o, e) => Choose(action);
            return button;
        }

        internal static FrameworkElement BuildIcon(string glyph, Brush brush)
        {
            var path = new Path {
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                SnapsToDevicePixels = true
            };
            switch (glyph)
            {
                case "home":
                    path.Data = Geometry.Parse("M3,10 L10,3 L17,10 M5,9 L5,17 L15,17 L15,9");
                    path.Stroke = brush;
                    break;
                case "settings":
                    path.Data = Geometry.Parse("M3,6 L17,6 M3,14 L17,14 M7,3 L7,9 M13,11 L13,17");
                    path.Stroke = brush;
                    break;
                case "pause":
                    path.Data = Geometry.Parse("M5.5,4 L9,4 L9,16 L5.5,16 Z M11,4 L14.5,4 L14.5,16 L11,16 Z");
                    path.Fill = brush;
                    path.Stroke = null;
                    path.StrokeThickness = 0;
                    break;
                case "play":
                    path.Data = Geometry.Parse("M6.5,4 L16,10 L6.5,16 Z");
                    path.Fill = brush;
                    path.Stroke = null;
                    path.StrokeThickness = 0;
                    break;
                case "desktop":
                    path.Data = Geometry.Parse("M3,4 L17,4 L17,14 L3,14 Z M8,18 L12,18 M10,14 L10,18");
                    path.Stroke = brush;
                    break;
                case "lock":
                    path.Data = Geometry.Parse("M5,9 L15,9 L15,17 L5,17 Z M7,9 L7,6.5 C7,4.6 8.3,3.2 10,3.2 C11.7,3.2 13,4.6 13,6.5 L13,9");
                    path.Stroke = brush;
                    break;
                case "image":
                    path.Data = Geometry.Parse("M3,4 L17,4 L17,16 L3,16 Z M4,14 L8.5,9.5 L11.5,12.5 L14,10 L16.5,13");
                    path.Stroke = brush;
                    break;
                case "sync":
                    path.Data = Geometry.Parse("M3,6 L13,6 L13,13 L3,13 Z M7,13 L7,16 L17,16 L17,9 L13,9");
                    path.Stroke = brush;
                    break;
                case "restore":
                    path.Data = Geometry.Parse("M5,7 L3,10 L6.5,11 M3.5,10 C4.5,6.2 7.8,4 11.4,4.4 C15,4.9 17.4,8.2 16.9,11.8 C16.4,15.2 13.3,17.5 9.8,17.1");
                    path.Stroke = brush;
                    break;
                case "delete":
                    path.Data = Geometry.Parse("M4,5 L16,5 M8,5 L8,3.5 L12,3.5 L12,5 M6,5 L7,17 L13,17 L14,5 M9,8 L9,14 M11,8 L11,14");
                    path.Stroke = brush;
                    break;
                case "pin":
                    path.Data = Geometry.Parse("M7,4 L13,4 L12.2,8 L15,11 L15,12.5 L5,12.5 L5,11 L7.8,8 Z M10,12.5 L10,17");
                    path.Stroke = brush;
                    break;
                case "rename":
                    path.Data = Geometry.Parse("M4,16 L7,15.5 L15.5,7 L13,4.5 L4.5,13 Z M11.5,6.5 L13.5,8.5");
                    path.Stroke = brush;
                    break;
                default:
                    path.Data = Geometry.Parse("M4,3 L11,3 M4,3 L4,17 L11,17 M12,10 L19,10 M16,7 L19,10 L16,13");
                    path.Stroke = brush;
                    break;
            }
            return path;
        }

        void Choose(Action action)
        {
            if (actionTaken) return;
            actionTaken = true;
            dismissTimer.Stop();
            Close();
            if (action != null) Dispatcher.BeginInvoke(action, DispatcherPriority.Input);
        }

        // Position in physical pixels with SetWindowPos, so multi-monitor DPI
        // combinations keep the same gap beside the notification-area cursor.
        public void ShowNearCursor()
        {
            Show();
            UpdateLayout();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            RECT window;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out window))
            {
                Close();
                return;
            }

            int width = window.Right - window.Left;
            int height = window.Bottom - window.Top;
            POINT cursor;
            if (!GetCursorPos(out cursor))
            {
                Close();
                return;
            }

            RECT bounds = new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
            IntPtr monitor = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO)) };
                if (GetMonitorInfo(monitor, ref info)) bounds = info.rcMonitor;
            }

            // The window includes a transparent 22px shadow margin around the
            // 256-wide panel. Keep the panel itself 14px to the right and 10px
            // above the clicked tray icon, then keep it inside the monitor.
            int margin = 22;
            int gap = 8;
            int x = cursor.X - width + margin + 14;
            int y = cursor.Y - height + margin - 10;
            if (y + margin < bounds.Top + gap) y = cursor.Y + margin + 10;
            int minX = bounds.Left + gap - margin;
            int maxX = bounds.Right - gap - width + margin;
            int minY = bounds.Top + gap - margin;
            int maxY = bounds.Bottom - gap - height + margin;
            if (x < minX) x = minX;
            if (x > maxX) x = maxX;
            if (y < minY) y = minY;
            if (y > maxY) y = maxY;

            SetWindowPos(hwnd, new IntPtr(-1), x, y, width, height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW);
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fade);
            Activate();
            Focus();
            dismissReady = true;
        }
    }

    // Dark-themed popup menu anchored above the caret of the Editor's
    // "应用到壁纸和锁屏" split button: separate wallpaper / lock-screen
    // targets and independent restore actions.
    sealed class LockScreenMenu : Window
    {
        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO
        {
            public uint cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(POINT point, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr window, out RECT rect);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
            int width, int height, uint flags);

        const uint MONITOR_DEFAULTTONEAREST = 2;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint SWP_SHOWWINDOW = 0x0040;

        readonly DispatcherTimer dismissTimer = new DispatcherTimer {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        bool dismissReady, actionTaken;

        public LockScreenMenu(Window owner, string currentName, bool canRestoreWallpaper, bool canRestore,
            Action applyWallpaper, Action applyLockScreen, Action applyBoth,
            Action restoreWallpaper, Action restoreOriginal)
        {
            if (owner != null && owner.IsVisible) Owner = owner;
            Title = "壁纸与锁屏";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000;
            Top = -10000;
            Opacity = 0;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

            dismissTimer.Tick += (o, e) => {
                dismissTimer.Stop();
                if (!IsActive) Close();
            };
            Deactivated += (o, e) => {
                if (!dismissReady || actionTaken) return;
                dismissTimer.Stop();
                dismissTimer.Start();
            };
            Activated += (o, e) => dismissTimer.Stop();
            PreviewKeyDown += (o, e) => {
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            };

            BuildContent(currentName, canRestoreWallpaper, canRestore, applyWallpaper,
                applyLockScreen, applyBoth, restoreWallpaper, restoreOriginal);
        }

        protected override void OnClosed(EventArgs e)
        {
            dismissTimer.Stop();
            base.OnClosed(e);
        }

        void BuildContent(string currentName, bool canRestoreWallpaper, bool canRestore,
            Action applyWallpaper, Action applyLockScreen, Action applyBoth,
            Action restoreWallpaper, Action restoreOriginal)
        {
            TrayPalette p = TrayPalette.Dark();
            SolidColorBrush surface = new SolidColorBrush(p.Surface);
            SolidColorBrush border = new SolidColorBrush(p.Border);
            SolidColorBrush divider = new SolidColorBrush(p.Divider);
            SolidColorBrush text = new SolidColorBrush(p.Text);
            SolidColorBrush muted = new SolidColorBrush(p.Muted);
            SolidColorBrush icon = new SolidColorBrush(p.Icon);
            SolidColorBrush hover = new SolidColorBrush(p.Hover);
            SolidColorBrush pressed = new SolidColorBrush(p.Pressed);
            SolidColorBrush accent = new SolidColorBrush(p.Accent);

            var shadow = new DropShadowEffect {
                Color = p.Shadow,
                ShadowDepth = 4,
                Direction = 270,
                BlurRadius = 20,
                Opacity = p.ShadowOpacity,
                RenderingBias = RenderingBias.Performance
            };
            var frame = new Border {
                Width = 232,
                CornerRadius = new CornerRadius(12),
                Background = surface,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Effect = shadow,
                SnapsToDevicePixels = true
            };
            var stack = new StackPanel { Margin = new Thickness(6) };
            frame.Child = stack;

            var root = new Grid { Margin = new Thickness(18) };
            root.Children.Add(frame);
            Content = root;

            string statusLabel = string.IsNullOrEmpty(currentName)
                ? "当前锁屏：系统默认"
                : "当前锁屏：" + currentName;
            stack.Children.Add(TrayMenu.BuildSectionLabel(statusLabel, muted));
            stack.Children.Add(TrayMenu.BuildDivider(divider, new Thickness(6, 2, 6, 4)));

            Style itemStyle = TrayMenu.BuildItemStyle(hover, pressed, accent);
            stack.Children.Add(MakeItem("仅应用到壁纸", "desktop", applyWallpaper, itemStyle, text, icon, false, null));
            stack.Children.Add(MakeItem("仅应用到锁屏", "lock", applyLockScreen, itemStyle, text, icon, false, null));
            stack.Children.Add(MakeItem("同时应用到壁纸和锁屏", "sync", applyBoth, itemStyle, accent, accent, false, null));
            stack.Children.Add(TrayMenu.BuildDivider(divider, new Thickness(6, 4, 6, 4)));
            stack.Children.Add(MakeItem("还原系统壁纸", "restore", restoreWallpaper, itemStyle, text, icon, !canRestoreWallpaper,
                !canRestoreWallpaper ? "当前没有应用到桌面的壁纸" : null));
            stack.Children.Add(MakeItem("还原系统锁屏", "restore", restoreOriginal, itemStyle, text, icon, !canRestore,
                !canRestore ? "尚未修改过系统锁屏" : null));
        }

        Button MakeItem(string label, string glyph, Action action, Style style, Brush foreground, Brush iconBrush,
            bool disabled, string disabledTip)
        {
            var button = new Button {
                Style = style,
                IsEnabled = !disabled,
                ToolTip = disabled ? disabledTip : null
            };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(TrayMenu.BuildIcon(glyph, iconBrush));
            var caption = new TextBlock {
                Text = label,
                FontSize = 12.5,
                Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(caption, 1);
            row.Children.Add(caption);
            button.Content = row;
            button.Click += (o, e) => Choose(action);
            return button;
        }

        void Choose(Action action)
        {
            if (actionTaken) return;
            actionTaken = true;
            dismissTimer.Stop();
            Close();
            if (action != null) Dispatcher.BeginInvoke(action, DispatcherPriority.Input);
        }

        public void ShowAbove(FrameworkElement anchor)
        {
            if (anchor == null || !anchor.IsLoaded)
            {
                Close();
                return;
            }
            Point topLeft = anchor.PointToScreen(new Point(0, 0));
            Point bottomRight = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));

            Show();
            UpdateLayout();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            RECT window;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out window))
            {
                Close();
                return;
            }

            int width = window.Right - window.Left;
            int height = window.Bottom - window.Top;
            int margin = 18;
            int gap = 6;

            int x = (int)Math.Round(bottomRight.X) - width + margin;
            int y = (int)Math.Round(topLeft.Y) - height + margin - gap;

            RECT bounds = new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
            IntPtr mon = MonitorFromPoint(new POINT { X = (int)Math.Round(topLeft.X), Y = (int)Math.Round(topLeft.Y) }, MONITOR_DEFAULTTONEAREST);
            if (mon != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO)) };
                if (GetMonitorInfo(mon, ref info)) bounds = info.rcWork;
            }

            if (y + margin < bounds.Top + 6)
                y = (int)Math.Round(bottomRight.Y) - margin + gap;
            int minX = bounds.Left + 6 - margin;
            int maxX = bounds.Right - 6 - width + margin;
            int minY = bounds.Top + 6 - margin;
            int maxY = bounds.Bottom - 6 - height + margin;
            if (x < minX) x = minX;
            if (x > maxX) x = maxX;
            if (y < minY) y = minY;
            if (y > maxY) y = maxY;

            SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fade);
            Activate();
            Focus();
            dismissReady = true;
        }
    }
}
