using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Luminous
{
    static class DialogTheme
    {
        public static readonly SolidColorBrush Ink = Brush(11, 17, 25);
        public static readonly SolidColorBrush Surface = Brush(15, 23, 34);
        public static readonly SolidColorBrush Field = Brush(13, 21, 32);
        public static readonly SolidColorBrush Border = Brush(42, 59, 78);
        public static readonly SolidColorBrush Text = Brush(242, 246, 250);
        public static readonly SolidColorBrush Secondary = Brush(190, 204, 220);
        public static readonly SolidColorBrush Muted = Brush(166, 181, 199);
        public static readonly SolidColorBrush Mint = Brush(124, 235, 208);
        public static readonly SolidColorBrush ButtonBg = Brush(27, 38, 53);
        public static readonly SolidColorBrush Danger = Brush(255, 138, 130);

        const string ButtonStyleXaml = @"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
  <Setter Property='Height' Value='38'/>
  <Setter Property='MinWidth' Value='84'/>
  <Setter Property='Padding' Value='16,0'/>
  <Setter Property='BorderThickness' Value='1'/>
  <Setter Property='Cursor' Value='Hand'/>
  <Setter Property='FontWeight' Value='SemiBold'/>
  <Setter Property='FontSize' Value='13'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='Button'>
        <Border x:Name='Body' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='9' SnapsToDevicePixels='True'>
          <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Body' Property='Opacity' Value='.86'/></Trigger>
          <Trigger Property='IsPressed' Value='True'><Setter TargetName='Body' Property='Opacity' Value='.68'/></Trigger>
          <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Body' Property='BorderBrush' Value='#7CEBD0'/></Trigger>
          <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Body' Property='Opacity' Value='.42'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";

        const string TextBoxStyleXaml = @"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='TextBox'>
  <Setter Property='Background' Value='#0D1520'/>
  <Setter Property='Foreground' Value='#F2F6FA'/>
  <Setter Property='CaretBrush' Value='#7CEBD0'/>
  <Setter Property='SelectionBrush' Value='#2E6B65'/>
  <Setter Property='BorderBrush' Value='#2A3A4D'/>
  <Setter Property='BorderThickness' Value='1'/>
  <Setter Property='Height' Value='40'/>
  <Setter Property='FontSize' Value='14'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='TextBox'>
        <Border x:Name='Field' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='10' SnapsToDevicePixels='True'>
          <ScrollViewer x:Name='PART_ContentHost' Margin='12,0' VerticalAlignment='Center' Focusable='False'
                        HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsKeyboardFocused' Value='True'>
            <Setter TargetName='Field' Property='BorderBrush' Value='#7CEBD0'/>
          </Trigger>
          <Trigger Property='IsEnabled' Value='False'>
            <Setter TargetName='Field' Property='Opacity' Value='.5'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";

        public static readonly Style ButtonStyle = (Style)XamlReader.Parse(ButtonStyleXaml);
        public static readonly Style InputStyle = (Style)XamlReader.Parse(TextBoxStyleXaml);

        static SolidColorBrush Brush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public static Button MakeButton(string text, Brush background, Brush foreground, Brush border)
        {
            return new Button {
                Content = text,
                Style = ButtonStyle,
                Background = background,
                Foreground = foreground,
                BorderBrush = border ?? background
            };
        }

        public static Button SecondaryButton(string text)
        {
            return MakeButton(text, ButtonBg, Text, Border);
        }

        public static Button PrimaryButton(string text)
        {
            return MakeButton(text, Mint, Ink, Mint);
        }

        public static Button DangerButton(string text)
        {
            return MakeButton(text, Danger, Ink, Danger);
        }

        public static void ApplyWindow(Window dialog, Window owner, string title, double width)
        {
            bool owned = owner != null && owner.IsVisible;
            if (owned) dialog.Owner = owner;
            dialog.Title = title;
            dialog.Width = width;
            dialog.SizeToContent = SizeToContent.Height;
            dialog.ResizeMode = ResizeMode.NoResize;
            dialog.ShowInTaskbar = !owned;
            dialog.WindowStartupLocation = owned ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            if (owned) dialog.Icon = owner.Icon;
            dialog.Background = Ink;
            dialog.Foreground = Text;
            dialog.FontFamily = new FontFamily("Microsoft YaHei UI");
            dialog.FontSize = 14;
            dialog.UseLayoutRounding = true;
            dialog.SnapsToDevicePixels = true;
            dialog.SourceInitialized += (o, e) => WindowTheme.ApplyDarkTitleBar(dialog);
        }
    }

    sealed class SaveWallpaperDialog : Window
    {
        readonly TextBox input;
        public string ResultName { get; private set; }

        SaveWallpaperDialog(Window owner, string suggested)
        {
            ResultName = suggested;
            DialogTheme.ApplyWindow(this, owner, "保存到壁纸库", 384);
            var root = new StackPanel { Margin = new Thickness(24, 20, 24, 22) };
            root.Children.Add(new TextBlock {
                Text = "壁纸名称",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = DialogTheme.Secondary,
                Margin = new Thickness(0, 0, 0, 8)
            });
            input = new TextBox {
                Text = suggested ?? "",
                MaxLength = 50,
                Style = DialogTheme.InputStyle
            };
            root.Children.Add(input);
            var buttons = new StackPanel {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            var cancel = DialogTheme.SecondaryButton("取消");
            cancel.Width = 84;
            cancel.IsCancel = true;
            cancel.Click += (o, e) => { DialogResult = false; };
            var save = DialogTheme.PrimaryButton("保存");
            save.Width = 92;
            save.Margin = new Thickness(8, 0, 0, 0);
            save.IsDefault = true;
            save.Click += (o, e) => {
                string text = input.Text.Trim();
                if (text.Length > 0) ResultName = text;
                DialogResult = true;
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            root.Children.Add(buttons);
            Content = root;
            Loaded += (o, e) => {
                input.Focus();
                input.SelectAll();
            };
        }

        public static string Ask(Window owner, string suggested)
        {
            var dialog = new SaveWallpaperDialog(owner, suggested);
            return dialog.ShowDialog() == true ? dialog.ResultName : null;
        }
    }

    sealed class RenameWallpaperDialog : Window
    {
        readonly TextBox input;
        public string ResultName { get; private set; }

        RenameWallpaperDialog(Window owner, string currentName)
        {
            ResultName = currentName;
            DialogTheme.ApplyWindow(this, owner, "重命名壁纸", 384);
            var root = new StackPanel { Margin = new Thickness(24, 20, 24, 22) };
            root.Children.Add(new TextBlock {
                Text = "壁纸名称",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = DialogTheme.Secondary,
                Margin = new Thickness(0, 0, 0, 8)
            });
            input = new TextBox {
                Text = currentName ?? "",
                MaxLength = 50,
                Style = DialogTheme.InputStyle
            };
            root.Children.Add(input);
            var buttons = new StackPanel {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            var cancel = DialogTheme.SecondaryButton("取消");
            cancel.Width = 84;
            cancel.IsCancel = true;
            cancel.Click += (o, e) => { DialogResult = false; };
            var save = DialogTheme.PrimaryButton("保存");
            save.Width = 92;
            save.Margin = new Thickness(8, 0, 0, 0);
            save.IsDefault = true;
            save.Click += (o, e) => {
                string text = input.Text.Trim();
                if (text.Length > 0) ResultName = text;
                DialogResult = true;
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            root.Children.Add(buttons);
            Content = root;
            Loaded += (o, e) => {
                input.Focus();
                input.SelectAll();
            };
        }

        public static string Ask(Window owner, string currentName)
        {
            var dialog = new RenameWallpaperDialog(owner, currentName);
            return dialog.ShowDialog() == true ? dialog.ResultName : null;
        }
    }

    sealed class DeleteWallpaperDialog : Window
    {
        DeleteWallpaperDialog(Window owner, string name)
        {
            DialogTheme.ApplyWindow(this, owner, "删除壁纸", 400);
            var root = new StackPanel { Margin = new Thickness(24, 20, 24, 22) };
            root.Children.Add(new TextBlock {
                Text = "删除这张壁纸？",
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = DialogTheme.Text
            });
            root.Children.Add(new TextBlock {
                Text = "从壁纸库移除「" + name + "」。",
                FontSize = 13,
                Foreground = DialogTheme.Secondary,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
                Margin = new Thickness(0, 8, 0, 0)
            });
            var buttons = new StackPanel {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 20, 0, 0)
            };
            var cancel = DialogTheme.SecondaryButton("取消");
            cancel.Width = 84;
            cancel.IsCancel = true;
            cancel.IsDefault = true;
            cancel.Click += (o, e) => { DialogResult = false; };
            var delete = DialogTheme.DangerButton("删除");
            delete.Width = 88;
            delete.Margin = new Thickness(8, 0, 0, 0);
            delete.Click += (o, e) => { DialogResult = true; };
            buttons.Children.Add(cancel);
            buttons.Children.Add(delete);
            root.Children.Add(buttons);
            Content = root;
        }

        public static bool Confirm(Window owner, string name)
        {
            var dialog = new DeleteWallpaperDialog(owner, name);
            return dialog.ShowDialog() == true;
        }
    }

    // Dark popup anchored at the pointer for a wallpaper-library card. Keeps
    // the same chrome, spacing and hover language as the tray/lock menus.
    sealed class WallpaperMenu : Window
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

        public WallpaperMenu(Window owner, Scene scene, bool pinned,
            Action pinAction, Action renameAction, Action deleteAction)
        {
            if (owner != null && owner.IsVisible) Owner = owner;
            Title = "壁纸菜单";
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

            BuildContent(scene, pinned, pinAction, renameAction, deleteAction);
        }

        protected override void OnClosed(EventArgs e)
        {
            dismissTimer.Stop();
            base.OnClosed(e);
        }

        void BuildContent(Scene scene, bool pinned,
            Action pinAction, Action renameAction, Action deleteAction)
        {
            TrayPalette p = TrayPalette.Dark();
            SolidColorBrush surface = new SolidColorBrush(p.Surface);
            SolidColorBrush border = new SolidColorBrush(p.Border);
            SolidColorBrush divider = new SolidColorBrush(p.Divider);
            SolidColorBrush text = new SolidColorBrush(p.Text);
            SolidColorBrush muted = new SolidColorBrush(p.Muted);
            SolidColorBrush hover = new SolidColorBrush(p.Hover);
            SolidColorBrush pressed = new SolidColorBrush(p.Pressed);
            SolidColorBrush accent = new SolidColorBrush(p.Accent);
            SolidColorBrush danger = new SolidColorBrush(p.Danger);
            SolidColorBrush dangerHover = new SolidColorBrush(p.DangerHover);
            SolidColorBrush dangerPressed = new SolidColorBrush(p.DangerPressed);

            var shadow = new DropShadowEffect {
                Color = p.Shadow,
                ShadowDepth = 4,
                Direction = 270,
                BlurRadius = 20,
                Opacity = p.ShadowOpacity,
                RenderingBias = RenderingBias.Performance
            };
            var frame = new Border {
                Width = 208,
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

            stack.Children.Add(TrayMenu.BuildSectionLabel(scene != null ? scene.Name : "", muted));
            stack.Children.Add(TrayMenu.BuildDivider(divider, new Thickness(6, 2, 6, 4)));
            Style itemStyle = TrayMenu.BuildItemStyle(hover, pressed, accent);
            if (pinAction != null)
                stack.Children.Add(MakeItem(pinned ? "取消置顶" : "置顶", "pin", pinAction,
                    itemStyle, text, accent, true, null));
            bool canRename = renameAction != null;
            stack.Children.Add(MakeItem("重命名…", "rename", renameAction,
                itemStyle, canRename ? text : muted, canRename ? accent : muted,
                canRename, "内置壁纸不可重命名"));
            stack.Children.Add(TrayMenu.BuildDivider(divider, new Thickness(6, 4, 6, 4)));
            Style dangerStyle = TrayMenu.BuildItemStyle(dangerHover, dangerPressed, danger);
            bool canDelete = deleteAction != null;
            stack.Children.Add(MakeItem("删除壁纸", "delete", deleteAction,
                dangerStyle, danger, danger, canDelete, "内置壁纸不可删除"));
        }

        Button MakeItem(string label, string glyph, Action action, Style style,
            Brush foreground, Brush iconBrush, bool enabled, string disabledTip)
        {
            var button = new Button {
                Style = style,
                IsEnabled = enabled,
                ToolTip = enabled ? null : disabledTip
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

        public void ShowAt(Point screenPoint)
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
            int margin = 18;
            int x = (int)Math.Round(screenPoint.X) + 4 - margin;
            int y = (int)Math.Round(screenPoint.Y) + 4 - margin;

            RECT bounds = new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
            IntPtr monitor = MonitorFromPoint(new POINT {
                X = (int)Math.Round(screenPoint.X),
                Y = (int)Math.Round(screenPoint.Y)
            }, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO)) };
                if (GetMonitorInfo(monitor, ref info)) bounds = info.rcWork;
            }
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
