param(
    [switch]$Silent,
    [string]$InstallDir = ""
)

$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$PayloadRoot = Split-Path -Parent $ScriptDir
$VersionFile = Join-Path $PayloadRoot 'VERSION'
$AppVersion = if (Test-Path -LiteralPath $VersionFile) { (Get-Content -LiteralPath $VersionFile -Raw).Trim() } else { '3.4.1' }
$DefaultInstallDir = Join-Path (Join-Path $env:LOCALAPPDATA 'Programs') 'Luminous'
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = $DefaultInstallDir
}

function Find-DotNetFramework {
    $candidates = @(
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'),
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319')
    )
    foreach ($dir in $candidates) {
        if ((Test-Path -LiteralPath (Join-Path $dir 'csc.exe')) -and (Test-Path -LiteralPath (Join-Path $dir 'WPF\PresentationFramework.dll'))) {
            return $dir
        }
    }
    return $null
}

function Test-WebView2Installed {
    $guid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    $paths = @(
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$guid",
        "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$guid",
        "HKCU:\Software\Microsoft\EdgeUpdate\Clients\$guid"
    )
    foreach ($p in $paths) {
        try {
            if (Test-Path $p) {
                $pv = (Get-ItemProperty -Path $p -Name 'pv' -ErrorAction SilentlyContinue).pv
                if ($pv -and $pv -ne '0.0.0.0') { return $true }
            }
        } catch { }
    }
    return $false
}

function Stop-RunningLuminous {
    $procs = Get-Process -Name 'Luminous' -ErrorAction SilentlyContinue
    if ($procs) {
        foreach ($p in $procs) {
            try { $p.CloseMainWindow() | Out-Null } catch { }
        }
        Start-Sleep -Milliseconds 350
        $remaining = Get-Process -Name 'Luminous' -ErrorAction SilentlyContinue
        if ($remaining) {
            $remaining | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 500
        }
    }
}

function New-Shortcut {
    param(
        [string]$ShortcutPath,
        [string]$TargetPath,
        [string]$Arguments,
        [string]$WorkingDirectory,
        [string]$IconLocation,
        [string]$Description
    )
    $parent = Split-Path -Parent $ShortcutPath
    if (-not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    $shell = New-Object -ComObject WScript.Shell
    $sc = $shell.CreateShortcut($ShortcutPath)
    $sc.TargetPath = $TargetPath
    if ($Arguments) { $sc.Arguments = $Arguments }
    if ($WorkingDirectory) { $sc.WorkingDirectory = $WorkingDirectory }
    if ($IconLocation) { $sc.IconLocation = $IconLocation }
    if ($Description) { $sc.Description = $Description }
    $sc.Save()
}

function Write-AsciiBatch {
    param([string]$Path, [string]$Text)
    $crlf = ($Text -replace "`r`n", "`n") -replace "`n", "`r`n"
    [System.IO.File]::WriteAllText($Path, $crlf, [System.Text.Encoding]::ASCII)
}

function Invoke-BuildAndInstall {
    param(
        [string]$TargetDir,
        [bool]$CreateDesktopShortcut,
        [bool]$CreateStartMenu,
        [bool]$CreatePortableZip,
        [scriptblock]$ReportProgress
    )

    & $ReportProgress 8 "正在检查系统运行环境..."
    $framework = Find-DotNetFramework
    if (-not $framework) {
        throw "未找到 .NET Framework 4.x 编译环境（Windows 10 / 11 默认内置）。请启用或安装 .NET Framework 4.7.2 及以上版本后重试。"
    }
    $csc = Join-Path $framework 'csc.exe'

    & $ReportProgress 16 "正在关闭运行中的 Luminous..."
    Stop-RunningLuminous

    $stageDir = Join-Path ([System.IO.Path]::GetTempPath()) ("LuminousSetup_" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

    try {
        & $ReportProgress 28 "正在编译 Luminous $AppVersion 程序..."
        $stageExe = Join-Path $stageDir 'Luminous.exe'
        $flags = New-Object System.Collections.Generic.List[string]
        $flags.Add('/nologo')
        $flags.Add('/target:winexe')
        $flags.Add('/platform:anycpu')
        $flags.Add('/optimize+')
        $flags.Add("/out:$stageExe")
        $flags.Add('/win32manifest:Windows\Luminous.manifest')
        $flags.Add('/win32icon:Windows\Luminous.ico')
        $flags.Add('/resource:Windows\Editor.xaml,Editor.xaml')
        $flags.Add('/reference:System.Xaml.dll')
        $flags.Add('/reference:Windows\WebView2\Microsoft.Web.WebView2.Core.dll')
        $flags.Add('/reference:Windows\WebView2\Microsoft.Web.WebView2.Wpf.dll')
        $flags.Add('/reference:System.Windows.Forms.dll')
        $flags.Add('/reference:System.Drawing.dll')
        $flags.Add('/reference:System.IO.Compression.dll')
        $flags.Add('/reference:System.IO.Compression.FileSystem.dll')
        foreach ($lib in @('WindowsBase', 'PresentationFramework', 'PresentationCore')) {
            $flags.Add("/reference:$framework\WPF\$lib.dll")
        }

        $assetFiles = Get-ChildItem -LiteralPath (Join-Path $PayloadRoot 'Assets') -File |
            Where-Object { @('.png', '.jpg', '.html', '.csv') -contains $_.Extension.ToLowerInvariant() }
        foreach ($af in $assetFiles) {
            $flags.Add("/resource:Assets\$($af.Name),$($af.Name)")
        }

        $csFiles = Get-ChildItem -LiteralPath (Join-Path $PayloadRoot 'Windows') -Filter '*.cs' -File
        foreach ($cf in $csFiles) {
            $flags.Add("Windows\$($cf.Name)")
        }

        $rspPath = Join-Path $stageDir 'build.rsp'
        $rspLines = New-Object System.Collections.Generic.List[string]
        foreach ($arg in $flags) {
            if ($arg.IndexOf(' ') -ge 0) {
                $rspLines.Add('"' + $arg + '"')
            } else {
                $rspLines.Add($arg)
            }
        }
        [System.IO.File]::WriteAllLines($rspPath, $rspLines.ToArray(), [System.Text.UTF8Encoding]::new($true))

        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $csc
        $psi.Arguments = '"@' + $rspPath + '"'
        $psi.WorkingDirectory = $PayloadRoot
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true

        $proc = New-Object System.Diagnostics.Process
        $psi.StandardOutputEncoding = [System.Text.Encoding]::Default
        $psi.StandardErrorEncoding = [System.Text.Encoding]::Default
        $proc.StartInfo = $psi
        [void]$proc.Start()

        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $stderrTask = $proc.StandardError.ReadToEndAsync()

        $pct = 32
        while (-not $proc.HasExited) {
            if ($pct -lt 66) { $pct += 2 }
            & $ReportProgress $pct "正在生成本地可执行程序与内置壁纸资源..."
            Start-Sleep -Milliseconds 90
        }
        $proc.WaitForExit()
        $outText = $stdoutTask.Result
        $errText = $stderrTask.Result
        if ($proc.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $stageExe)) {
            $detail = ($outText + "`n" + $errText).Trim()
            throw ("编译失败（退出码 " + $proc.ExitCode + "）：`n" + $detail)
        }

        & $ReportProgress 72 "正在复制程序文件与 WebView2 组件..."
        New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null
        $installedExe = Join-Path $TargetDir 'Luminous.exe'
        Copy-Item -LiteralPath $stageExe -Destination $installedExe -Force
        # Windows starts this copy with /s as a secure screensaver while locked,
        # which is how the dynamic lock-screen animation reaches LockApp.
        Copy-Item -LiteralPath $stageExe -Destination (Join-Path $TargetDir 'Luminous.scr') -Force

        $wvSource = Join-Path $PayloadRoot 'Windows\WebView2'
        Get-ChildItem -LiteralPath $wvSource | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $TargetDir -Recurse -Force
        }
        Copy-Item -LiteralPath (Join-Path $PayloadRoot 'Windows\Luminous.ico') -Destination (Join-Path $TargetDir 'Luminous.ico') -Force
        Copy-Item -LiteralPath (Join-Path $PayloadRoot 'Windows\Uninstall.ps1') -Destination (Join-Path $TargetDir 'Uninstall.ps1') -Force

        $uninstallBat = Join-Path $TargetDir 'Uninstall-Luminous.bat'
        Write-AsciiBatch -Path $uninstallBat -Text @"
@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File "%~dp0Uninstall.ps1" %*
"@

        $iconLoc = (Join-Path $TargetDir 'Luminous.ico') + ',0'

        & $ReportProgress 84 "正在创建快捷方式并注册卸载入口..."
        if ($CreateDesktopShortcut) {
            $desktop = [Environment]::GetFolderPath('Desktop')
            New-Shortcut `
                -ShortcutPath (Join-Path $desktop 'Luminous 流光壁纸.lnk') `
                -TargetPath $installedExe `
                -Arguments '' `
                -WorkingDirectory $TargetDir `
                -IconLocation $iconLoc `
                -Description "Luminous 流光壁纸 $AppVersion"
        }

        if ($CreateStartMenu) {
            $startDir = Join-Path ([Environment]::GetFolderPath('Programs')) 'Luminous'
            New-Shortcut `
                -ShortcutPath (Join-Path $startDir 'Luminous 流光壁纸.lnk') `
                -TargetPath $installedExe `
                -Arguments '' `
                -WorkingDirectory $TargetDir `
                -IconLocation $iconLoc `
                -Description "Luminous 流光壁纸 $AppVersion"
            New-Shortcut `
                -ShortcutPath (Join-Path $startDir '卸载 Luminous.lnk') `
                -TargetPath 'powershell.exe' `
                -Arguments ('-NoProfile -ExecutionPolicy Bypass -STA -File "' + (Join-Path $TargetDir 'Uninstall.ps1') + '"') `
                -WorkingDirectory $TargetDir `
                -IconLocation $iconLoc `
                -Description '卸载 Luminous 流光壁纸'
        }

        # Register in Windows Settings -> Installed Apps (per-user, no UAC required)
        $regPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LuminousWallpaper'
        New-Item -Path $regPath -Force | Out-Null
        $sizeKb = [int][Math]::Ceiling(((Get-ChildItem -LiteralPath $TargetDir -Recurse -File | Measure-Object -Property Length -Sum).Sum) / 1024)
        Set-ItemProperty -Path $regPath -Name 'DisplayName' -Value 'Luminous 流光壁纸'
        Set-ItemProperty -Path $regPath -Name 'DisplayVersion' -Value $AppVersion
        Set-ItemProperty -Path $regPath -Name 'Publisher' -Value 'Luminous'
        Set-ItemProperty -Path $regPath -Name 'InstallLocation' -Value $TargetDir
        Set-ItemProperty -Path $regPath -Name 'DisplayIcon' -Value $installedExe
        Set-ItemProperty -Path $regPath -Name 'EstimatedSize' -Type DWord -Value $sizeKb
        Set-ItemProperty -Path $regPath -Name 'NoModify' -Type DWord -Value 1
        Set-ItemProperty -Path $regPath -Name 'NoRepair' -Type DWord -Value 1
        Set-ItemProperty -Path $regPath -Name 'UninstallString' -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File "' + (Join-Path $TargetDir 'Uninstall.ps1') + '"')

        if ($CreatePortableZip) {
            & $ReportProgress 92 "正在桌面生成绿色便携压缩包..."
            $portableZip = Join-Path ([Environment]::GetFolderPath('Desktop')) ("Luminous-$AppVersion-Windows-Portable.zip")
            if (Test-Path -LiteralPath $portableZip) {
                Remove-Item -LiteralPath $portableZip -Force
            }
            $portableItems = @(
                (Join-Path $TargetDir 'Luminous.exe'),
                (Join-Path $TargetDir 'Luminous.scr'),
                (Join-Path $TargetDir 'Microsoft.Web.WebView2.Core.dll'),
                (Join-Path $TargetDir 'Microsoft.Web.WebView2.Wpf.dll'),
                (Join-Path $TargetDir 'runtimes'),
                (Join-Path $TargetDir 'LICENSE.txt'),
                (Join-Path $TargetDir 'NOTICE.txt')
            ) | Where-Object { Test-Path -LiteralPath $_ }
            Compress-Archive -Path $portableItems -DestinationPath $portableZip -Force
        }

        & $ReportProgress 100 "安装完成！"
        return $installedExe
    }
    finally {
        if (Test-Path -LiteralPath $stageDir) {
            Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

if ($Silent) {
    $exe = Invoke-BuildAndInstall `
        -TargetDir $InstallDir `
        -CreateDesktopShortcut $true `
        -CreateStartMenu $true `
        -CreatePortableZip $false `
        -ReportProgress { param($p, $msg) Write-Host "[$p%] $msg" }
    Write-Host "Installed: $exe"
    exit 0
}

Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase
Add-Type -AssemblyName System.Windows.Forms

# Hide the launcher console window once WPF is loaded cleanly.
try {
    Add-Type -Name NativeConsole -Namespace LuminousSetup -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
'@
    $hwnd = [LuminousSetup.NativeConsole]::GetConsoleWindow()
    if ($hwnd -ne [IntPtr]::Zero) { [void][LuminousSetup.NativeConsole]::ShowWindow($hwnd, 0) }
} catch { }

$xaml = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Luminous 流光壁纸 $AppVersion · 安装向导"
        Width="560" SizeToContent="Height" ResizeMode="NoResize"
        WindowStartupLocation="CenterScreen"
        Background="#0F131B" Foreground="White"
        FontFamily="Microsoft YaHei UI" FontSize="13">
    <Window.Resources>
        <SolidColorBrush x:Key="Mint" Color="#75E8CC"/>
        <SolidColorBrush x:Key="Muted" Color="#A6B3C7"/>
        <Style TargetType="Button">
            <Setter Property="Background" Value="#282E3B"/>
            <Setter Property="Foreground" Value="White"/>
            <Setter Property="Height" Value="36"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border Background="{TemplateBinding Background}" CornerRadius="8" x:Name="Body">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="Body" Property="Opacity" Value=".85"/>
                            </Trigger>
                            <Trigger Property="IsPressed" Value="True">
                                <Setter TargetName="Body" Property="Opacity" Value=".65"/>
                            </Trigger>
                            <Trigger Property="IsEnabled" Value="False">
                                <Setter TargetName="Body" Property="Opacity" Value=".45"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <StackPanel Margin="24,20,24,22">
        <Grid Margin="0,0,0,14">
            <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                <Image Name="Logo" Width="38" Height="38" Margin="0,0,12,0"/>
                <StackPanel VerticalAlignment="Center">
                    <TextBlock Text="Luminous 流光壁纸" FontSize="20" FontWeight="Bold" Foreground="White"/>
                    <TextBlock Text="版本 $AppVersion · Windows 一键安装程序（免管理员权限）" FontSize="12" Foreground="{StaticResource Muted}" Margin="0,2,0,0"/>
                </StackPanel>
            </StackPanel>
        </Grid>

        <Border Background="#181C26" CornerRadius="12" Padding="16,12" Margin="0,0,0,12">
            <StackPanel>
                <TextBlock Text="版本亮点" FontSize="13" FontWeight="SemiBold" Foreground="{StaticResource Mint}" Margin="0,0,0,6"/>
                <TextBlock TextWrapping="Wrap" Foreground="#DCE3EE" LineHeight="20" FontSize="12.5"
                           Text="• 独立锁屏壁纸支持（动态播放 + 高清静帧）：可将任意内置 WebGL/2.5D 动态场景、4K 视频当前帧、静态照片或本地图片一键设为 Windows 锁屏；动态壁纸在锁定会话后自动以 Luminous.scr 安全屏保全屏播放动画，解锁后还原原屏保，首次修改前自动备份原锁屏（含 Windows 聚焦）并支持随时一键还原&#x0a;• 扩充至 14 套精选动态壁纸：11 套电影级视听旗舰（新增深海荧光水母与霓虹赛博雨巷，升级声浪深空星环，含零循环 RK4 黑洞与冰湖极光）+ 3 套高美学「摸鱼小游戏」（像素萌宠/禅堂木鱼/云端筑塔）&#x0a;• 实时 WASAPI 音频频谱 + 灵动音乐胶囊 + 静态照片一键 2.5D 活体画境 + 零拷贝离线引擎支持 4K60 视频与 Web 场景包，全屏游戏自动 0 占用暂停，兼容 Win10 / Win11 26H2"/>
            </StackPanel>
        </Border>

        <Border Background="#181C26" CornerRadius="12" Padding="16,12" Margin="0,0,0,12">
            <StackPanel>
                <TextBlock Text="安装位置" FontSize="13" FontWeight="SemiBold" Foreground="White" Margin="0,0,0,8"/>
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="*"/>
                        <ColumnDefinition Width="78"/>
                    </Grid.ColumnDefinitions>
                    <TextBox Name="PathBox" Height="34" VerticalContentAlignment="Center" Padding="10,0"
                             Background="#0F131B" Foreground="White" BorderBrush="#31394A" BorderThickness="1"
                             CaretBrush="White"/>
                    <Button Name="BrowseBtn" Grid.Column="1" Height="34" Margin="8,0,0,0">浏览…</Button>
                </Grid>
                <StackPanel Margin="0,12,0,0">
                    <CheckBox Name="DesktopBox" Content="创建桌面快捷方式" IsChecked="True" Foreground="White" Margin="0,0,0,6"/>
                    <CheckBox Name="StartMenuBox" Content="创建开始菜单快捷方式与系统卸载入口" IsChecked="True" Foreground="White" Margin="0,0,0,6"/>
                    <CheckBox Name="LaunchBox" Content="安装完成后立即启动 Luminous" IsChecked="True" Foreground="White" Margin="0,0,0,6"/>
                    <CheckBox Name="PortableBox" Content="同时在桌面生成绿色便携版压缩包（方便拷到其他电脑直接运行）" IsChecked="False" Foreground="#C8D2E3"/>
                </StackPanel>
            </StackPanel>
        </Border>

        <Border Name="EnvCard" Background="#181C26" CornerRadius="10" Padding="14,10" Margin="0,0,0,12">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>
                <TextBlock Name="EnvText" TextWrapping="Wrap" FontSize="12" Foreground="{StaticResource Muted}" VerticalAlignment="Center"/>
                <Button Name="WebViewBtn" Grid.Column="1" Height="28" Padding="10,0" Margin="10,0,0,0" Visibility="Collapsed" FontSize="12">下载 WebView2</Button>
            </Grid>
        </Border>

        <StackPanel Margin="0,0,0,14">
            <TextBlock Name="StatusText" Text="准备就绪，点击「立即安装」开始（通常需 5~10 秒）" FontSize="12" Foreground="{StaticResource Muted}" Margin="0,0,0,6"/>
            <ProgressBar Name="Progress" Height="8" Minimum="0" Maximum="100" Value="0"
                         Background="#232938" Foreground="{StaticResource Mint}" BorderThickness="0"/>
        </StackPanel>

        <Grid>
            <Button Name="CancelBtn" Width="96" HorizontalAlignment="Left">取消</Button>
            <Button Name="InstallBtn" Width="156" HorizontalAlignment="Right"
                    Background="{StaticResource Mint}" Foreground="#0F131B">立即安装</Button>
        </Grid>
    </StackPanel>
</Window>
"@

$xmlDoc = New-Object System.Xml.XmlDocument
$xmlDoc.LoadXml($xaml)
$reader = New-Object System.Xml.XmlNodeReader $xmlDoc
$window = [Windows.Markup.XamlReader]::Load($reader)

$logoImg = $window.FindName('Logo')
$pathBox = $window.FindName('PathBox')
$browseBtn = $window.FindName('BrowseBtn')
$desktopBox = $window.FindName('DesktopBox')
$startMenuBox = $window.FindName('StartMenuBox')
$launchBox = $window.FindName('LaunchBox')
$portableBox = $window.FindName('PortableBox')
$envText = $window.FindName('EnvText')
$webViewBtn = $window.FindName('WebViewBtn')
$statusText = $window.FindName('StatusText')
$progress = $window.FindName('Progress')
$cancelBtn = $window.FindName('CancelBtn')
$installBtn = $window.FindName('InstallBtn')

$iconPng = Join-Path $PayloadRoot 'Assets\icon.png'
if (Test-Path -LiteralPath $iconPng) {
    $iconBytes = [System.IO.File]::ReadAllBytes($iconPng)
    $ms = New-Object System.IO.MemoryStream(,$iconBytes)
    $bmp = New-Object System.Windows.Media.Imaging.BitmapImage
    $bmp.BeginInit()
    $bmp.StreamSource = $ms
    $bmp.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
    $bmp.EndInit()
    $bmp.Freeze()
    $ms.Dispose()
    $logoImg.Source = $bmp
    $window.Icon = $bmp
}

$pathBox.Text = $InstallDir

$hasNet = $null -ne (Find-DotNetFramework)
$hasWv2 = Test-WebView2Installed
if (-not $hasNet) {
    $envText.Text = "⚠ 未检测到 .NET Framework 4.x 环境，可能无法完成安装。"
    $envText.Foreground = [System.Windows.Media.Brushes]::Orange
} elseif ($hasWv2) {
    $envText.Text = "✓ 运行环境就绪：已检测到 .NET Framework 4.x 与 Edge WebView2 运行时，可直接完全离线安装。"
    $envText.Foreground = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(117, 232, 204))
} else {
    $envText.Text = "⚠ 已检测到 .NET 4.x，但未检测到 Edge WebView2 运行时。可先完成安装，再点右侧安装 WebView2 以播放 HTML 动态壁纸。"
    $envText.Foreground = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(250, 204, 117))
    $webViewBtn.Visibility = [System.Windows.Visibility]::Visible
}

$webViewBtn.Add_Click({
    try { Start-Process 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' } catch { }
})

$browseBtn.Add_Click({
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = '选择 Luminous 安装目录'
    $dlg.SelectedPath = $pathBox.Text
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $chosen = $dlg.SelectedPath
        if ((Split-Path -Leaf $chosen) -ne 'Luminous') {
            $chosen = Join-Path $chosen 'Luminous'
        }
        $pathBox.Text = $chosen
    }
})

$script:finished = $false
$script:installedExePath = $null

$cancelBtn.Add_Click({ $window.Close() })

$pumpUi = {
    $frame = New-Object System.Windows.Threading.DispatcherFrame
    $window.Dispatcher.BeginInvoke(
        [System.Windows.Threading.DispatcherPriority]::Background,
        [System.Windows.Threading.DispatcherOperationCallback]{ param($f) $f.Continue = $false; return $null },
        $frame
    ) | Out-Null
    [System.Windows.Threading.Dispatcher]::PushFrame($frame)
}

$installBtn.Add_Click({
    if ($script:finished) {
        $window.Close()
        return
    }

    $target = $pathBox.Text.Trim()
    if ([string]::IsNullOrWhiteSpace($target)) {
        [System.Windows.MessageBox]::Show($window, '请填写有效的安装路径。', 'Luminous 安装向导', 'OK', 'Warning') | Out-Null
        return
    }

    $installBtn.IsEnabled = $false
    $cancelBtn.IsEnabled = $false
    $browseBtn.IsEnabled = $false
    $pathBox.IsEnabled = $false
    $desktopBox.IsEnabled = $false
    $startMenuBox.IsEnabled = $false
    $launchBox.IsEnabled = $false
    $portableBox.IsEnabled = $false

    try {
        $exePath = Invoke-BuildAndInstall `
            -TargetDir $target `
            -CreateDesktopShortcut ($desktopBox.IsChecked -eq $true) `
            -CreateStartMenu ($startMenuBox.IsChecked -eq $true) `
            -CreatePortableZip ($portableBox.IsChecked -eq $true) `
            -ReportProgress {
                param($pct, $msg)
                $progress.Value = $pct
                $statusText.Text = $msg
                & $pumpUi
            }

        $script:installedExePath = $exePath
        $script:finished = $true
        $statusText.Foreground = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(117, 232, 204))
        $statusText.Text = "✓ Luminous $AppVersion 已成功安装至 $target"
        $installBtn.Content = '完成'
        $installBtn.IsEnabled = $true
        $cancelBtn.Visibility = [System.Windows.Visibility]::Collapsed
        & $pumpUi

        if ($launchBox.IsChecked -eq $true) {
            Start-Process -FilePath $exePath -WorkingDirectory $target
        }
    }
    catch {
        $progress.Value = 0
        $statusText.Foreground = [System.Windows.Media.Brushes]::Salmon
        $statusText.Text = '安装失败，请查看错误详情。'
        [System.Windows.MessageBox]::Show($window, $_.Exception.Message, 'Luminous 安装失败', 'OK', 'Error') | Out-Null
        $installBtn.IsEnabled = $true
        $cancelBtn.IsEnabled = $true
        $browseBtn.IsEnabled = $true
        $pathBox.IsEnabled = $true
        $desktopBox.IsEnabled = $true
        $startMenuBox.IsEnabled = $true
        $launchBox.IsEnabled = $true
        $portableBox.IsEnabled = $true
    }
})

[void]$window.ShowDialog()
