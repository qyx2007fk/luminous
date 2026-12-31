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

# Restore the user's original Windows screensaver if the dynamic lock screen
# had armed Luminous.scr. The state file is readable as plain XML.
$luminousDataDir = Join-Path $env:LOCALAPPDATA 'LuminousWallpaper'
$lockStatePath = Join-Path $luminousDataDir 'LockScreen\state.xml'
$lockMarkerPath = Join-Path $luminousDataDir 'LockScreen\screensaver.lock'
if (Test-Path -LiteralPath $lockMarkerPath) {
    Remove-Item -LiteralPath $lockMarkerPath -Force -ErrorAction SilentlyContinue
}
if (Test-Path -LiteralPath $lockStatePath) {
    try {
        [xml]$lockState = Get-Content -LiteralPath $lockStatePath -Raw
        $root = $lockState.LockScreenState
        if ($root -and $root.OriginalScreenSaverCaptured -eq 'true') {
            $desktopKey = 'HKCU:\Control Panel\Desktop'
            New-Item -Path $desktopKey -Force | Out-Null
            $originalPath = [string]$root.OriginalScreenSaverPath
            if ([string]::IsNullOrEmpty($originalPath)) {
                Remove-ItemProperty -Path $desktopKey -Name 'SCRNSAVE.EXE' -ErrorAction SilentlyContinue
            } else {
                Set-ItemProperty -Path $desktopKey -Name 'SCRNSAVE.EXE' -Value $originalPath -Type String
            }
            foreach ($pair in @(
                @('ScreenSaveActive', $root.OriginalScreenSaveActive),
                @('ScreenSaveTimeOut', $root.OriginalScreenSaveTimeOut),
                @('ScreenSaverIsSecure', $root.OriginalScreenSaverIsSecure)
            )) {
                $name = [string]$pair[0]
                $value = [string]$pair[1]
                if ([string]::IsNullOrEmpty($value) -or $value -eq '-1') {
                    Remove-ItemProperty -Path $desktopKey -Name $name -ErrorAction SilentlyContinue
                } else {
                    Set-ItemProperty -Path $desktopKey -Name $name -Value $value -Type String
                }
            }
            # Let the running shell drop the temporary screensaver values.
            try {
                Add-Type -Namespace LuminousUninstall -Name NativeDeskSettings -MemberDefinition @'
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool SendNotifyMessage(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam);
'@ -ErrorAction SilentlyContinue
                [LuminousUninstall.NativeDeskSettings]::SendNotifyMessage([IntPtr]0xffff, 0x001A, [IntPtr]::Zero, 'Control Panel\Desktop') | Out-Null
            } catch { }
        }
    } catch { }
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
