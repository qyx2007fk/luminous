$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$version = (Get-Content VERSION -Raw).Trim()
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path $framework)) { $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
New-Item -ItemType Directory -Force -Path dist | Out-Null
$flags = @('/nologo','/target:winexe','/platform:anycpu','/optimize+','/out:dist\Luminous.exe',
    '/win32manifest:Windows\Luminous.manifest','/win32icon:Windows\Luminous.ico',
    '/resource:Windows\Editor.xaml,Editor.xaml', '/reference:System.Xaml.dll',
    '/reference:Windows\WebView2\Microsoft.Web.WebView2.Core.dll',
    '/reference:Windows\WebView2\Microsoft.Web.WebView2.Wpf.dll',
    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll',
    '/reference:System.IO.Compression.dll','/reference:System.IO.Compression.FileSystem.dll')
foreach ($lib in 'WindowsBase','PresentationFramework','PresentationCore') {
    $flags += "/reference:$framework\WPF\$lib.dll"
}
Get-ChildItem Assets -File | Where-Object { $_.Extension -in '.png','.jpg','.html','.csv' } | ForEach-Object {
    $flags += "/resource:$($_.FullName),$($_.Name)"
}
& "$framework\csc.exe" @flags Windows\*.cs
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Copy-Item dist\Luminous.exe dist\Luminous.scr -Force
Copy-Item Windows\WebView2\* dist -Recurse -Force
Compress-Archive -Path dist\Luminous.exe,dist\Luminous.scr,dist\*.dll,dist\runtimes,dist\LICENSE.txt,dist\NOTICE.txt -DestinationPath "dist\Luminous-$version-Windows.zip" -Force
