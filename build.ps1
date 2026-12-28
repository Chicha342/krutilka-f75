# Builds Krutilka.exe with the C# compiler that ships with Windows. No SDK needed.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src = Join-Path $root 'src'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wm = "$env:WINDIR\System32\WinMetadata"

# Icon: the knob, drawn at every size and packed as PNG entries in one .ico
Add-Type -AssemblyName System.Drawing
$ico = Join-Path $src 'app.ico'
$pngs = foreach ($s in 16, 20, 24, 32, 48, 64, 256) {
    $bmp = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $ink = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(27, 33, 46))
    $g.FillEllipse($ink, 0, 0, $s - 1, $s - 1)
    $m = $s * 0.15
    $pen = New-Object Drawing.Pen ([Drawing.Color]::White), ($s * 0.1)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawArc($pen, [single]$m, [single]$m, [single]($s - 1 - 2 * $m), [single]($s - 1 - 2 * $m), 135, 200)
    $g.DrawLine($pen, [single]($s * 0.5), [single]($s * 0.5), [single]($s * 0.62), [single]($s * 0.4))
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    [pscustomobject]@{ Size = $s; Data = $ms.ToArray() }
}
$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$off = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $b = [byte]($p.Size % 256)
    $w.Write($b); $w.Write($b); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$p.Data.Length); $w.Write([uint32]$off)
    $off += $p.Data.Length
}
foreach ($p in $pngs) { $w.Write([byte[]]$p.Data) }
[IO.File]::WriteAllBytes($ico, $out.ToArray())

$refs = 'System.dll', 'System.Core.dll', 'System.Security.dll', 'System.Web.Extensions.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Xaml.dll',
    'System.Runtime.dll', 'System.Runtime.InteropServices.WindowsRuntime.dll', 'System.Threading.Tasks.dll', 'System.Runtime.WindowsRuntime.dll',
    'WPF\PresentationFramework.dll', 'WPF\PresentationCore.dll', 'WPF\WindowsBase.dll', 'WPF\UIAutomationClient.dll', 'WPF\UIAutomationTypes.dll' | ForEach-Object { "/r:$fw\$_" }
$refs += 'Windows.Foundation.winmd', 'Windows.Media.winmd', 'Windows.Storage.winmd' | ForEach-Object { "/r:$wm\$_" }

& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /warn:4 `
    "/out:$root\Krutilka.exe" "/win32icon:$ico" "/win32manifest:$src\app.manifest" `
    "/res:$src\MainWindow.xaml,MainWindow.xaml" "/res:$ico,app.ico" $refs `
    "$src\App.cs" "$src\Keyboard.cs" "$src\KeyboardView.cs" "$src\Badge.cs" "$src\Discord.cs" "$src\DiscordRpc.cs" "$src\Knob.cs" "$src\Overlay.cs" "$src\Spotify.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Get-Item "$root\Krutilka.exe" | Select-Object Name, Length
