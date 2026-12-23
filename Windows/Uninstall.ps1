param(
    [switch]$Silent,
    [switch]$RemoveUserData
)

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName PresentationFramework -ErrorAction SilentlyContinue

if (-not $Silent) {
    try {
        Add-Type -Name NativeConsole -Namespace LuminousUninstall -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
'@
        $hwnd = [LuminousUninstall.NativeConsole]::GetConsoleWindow()
        if ($hwnd -ne [IntPtr]::Zero) { [void][LuminousUninstall.NativeConsole]::ShowWindow($hwnd, 0) }
    } catch { }
}

$regPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LuminousWallpaper'
$defaultDir = Join-Path (Join-Path $env:LOCALAPPDATA 'Programs') 'Luminous'
$installDir = $defaultDir

try {
    if (Test-Path $regPath) {
        $loc = (Get-ItemProperty -Path $regPath -Name 'InstallLocation' -ErrorAction SilentlyContinue).InstallLocation
        if (-not [string]::IsNullOrWhiteSpace($loc)) {
            $installDir = $loc
        }
    }
} catch { }

if (-not $Silent) {
    $confirm = [System.Windows.MessageBox]::Show(
        "确定要卸载 Luminous 流光壁纸吗？`n`n安装目录：$installDir",
        '卸载 Luminous 流光壁纸',
        [System.Windows.MessageBoxButton]::YesNo,
        [System.Windows.MessageBoxImage]::Question
    )
    if ($confirm -ne [System.Windows.MessageBoxResult]::Yes) {
        exit 0
    }

    $dataDir = Join-Path $env:LOCALAPPDATA 'LuminousWallpaper'
    if (Test-Path -LiteralPath $dataDir) {
        $delData = [System.Windows.MessageBox]::Show(
            "是否同时清除个人壁纸库与设置文件？`n（选择「否」将保留你导入的壁纸和偏好设置）",
            '卸载 Luminous 流光壁纸',
            [System.Windows.MessageBoxButton]::YesNo,
            [System.Windows.MessageBoxImage]::Question
        )
        if ($delData -eq [System.Windows.MessageBoxResult]::Yes) {
            $RemoveUserData = $true
        }
    }
}

# Stop running Luminous processes
$procs = Get-Process -Name 'Luminous' -ErrorAction SilentlyContinue
if ($procs) {
    foreach ($p in $procs) { try { $p.CloseMainWindow() | Out-Null } catch { } }
    Start-Sleep -Milliseconds 350
    Get-Process -Name 'Luminous' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 450
}

# Remove shortcuts
$desktopShortcut = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Luminous 流光壁纸.lnk'
if (Test-Path -LiteralPath $desktopShortcut) {
    Remove-Item -LiteralPath $desktopShortcut -Force -ErrorAction SilentlyContinue
}
$startDir = Join-Path ([Environment]::GetFolderPath('Programs')) 'Luminous'
if (Test-Path -LiteralPath $startDir) {
    Remove-Item -LiteralPath $startDir -Recurse -Force -ErrorAction SilentlyContinue
}

# Remove uninstall registry entry
if (Test-Path $regPath) {
    Remove-Item -Path $regPath -Force -ErrorAction SilentlyContinue
}

# Remove the launch-at-login value created by the Settings dialog
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Test-Path $runKey) {
    Remove-ItemProperty -Path $runKey -Name 'Luminous' -ErrorAction SilentlyContinue
}

# Optionally remove user data
if ($RemoveUserData) {
    $dataDir = Join-Path $env:LOCALAPPDATA 'LuminousWallpaper'
    if (Test-Path -LiteralPath $dataDir) {
        Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Remove installation directory (deferred via cmd if uninstalling from inside installDir)
if (Test-Path -LiteralPath $installDir) {
    $scriptFull = [System.IO.Path]::GetFullPath($MyInvocation.MyCommand.Path)
    $installFull = [System.IO.Path]::GetFullPath($installDir).TrimEnd('\')
    if ($scriptFull.StartsWith($installFull + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        Start-Process -FilePath 'cmd.exe' -ArgumentList ('/c ping 127.0.0.1 -n 2 >nul & rmdir /s /q "' + $installFull + '"') -WindowStyle Hidden
    } else {
        Remove-Item -LiteralPath $installDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (-not $Silent) {
    [System.Windows.MessageBox]::Show(
        'Luminous 流光壁纸已卸载完成。',
        '卸载完成',
        [System.Windows.MessageBoxButton]::OK,
        [System.Windows.MessageBoxImage]::Information
    ) | Out-Null
}
