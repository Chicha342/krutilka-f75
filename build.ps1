# Builds Trio.exe with the C# compiler that ships with Windows. No SDK needed.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src = Join-Path $root 'src'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wm = "$env:WINDIR\System32\WinMetadata"

# Icon: a total eclipse. The black disc slides over a ring that runs amber, pink, violet, blue. Computed per pixel at every size.
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @"
using System; using System.Drawing; using System.Drawing.Imaging; using System.IO; using System.Runtime.InteropServices;
public static class EclipseIcon
{
    static readonly double[,] Sweep = { { 0, 255, 196, 92 }, { .16, 255, 150, 70 }, { .36, 245, 86, 143 }, { .58, 124, 92, 255 }, { .8, 53, 183, 255 }, { 1, 190, 226, 255 } };

    static double Over(double under, double over, double a) { return under + (over - under) * a; }
    static double Smooth(double d) { return Math.Max(0, Math.Min(1, .5 - d)); }

    /// Classic bitmap entry: GDI+ garbles small PNG entries, and the tray icon goes through it.
    public static byte[] Bmp(int size)
    {
        var px = Pixels(size); int mask = (size + 31) / 32 * 4;
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write(40); w.Write(size); w.Write(size * 2); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(px.Length + mask * size);
        w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (int y = size - 1; y >= 0; y--) w.Write(px, y * size * 4, size * 4);
        for (int y = size - 1; y >= 0; y--)
        {
            var row = new byte[mask];
            for (int x = 0; x < size; x++) if (px[(y * size + x) * 4 + 3] == 0) row[x / 8] |= (byte)(128 >> (x % 8));
            w.Write(row);
        }
        return ms.ToArray();
    }

    static byte[] Pixels(int size)
    {
        const int SS = 4; bool tiny = size <= 24;
        double unit = 256.0 / size, sun = tiny ? 92 : 79, moon = tiny ? 57 : 67, shift = tiny ? 4 : 7, k = Math.Sqrt(.5);
        double mx = 128 - shift * k, my = 128 + shift * k, fx = 128 + (sun - 6) * k, fy = 128 - (sun - 6) * k;
        var px = new byte[size * size * 4];
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
        {
            double R = 0, G = 0, B = 0, A = 0;
            for (int j = 0; j < SS; j++) for (int i = 0; i < SS; i++)
            {
                double u = (x + (i + .5) / SS) * unit, v = (y + (j + .5) / SS) * unit;
                double qx = Math.Max(Math.Abs(u - 128) - 66, 0), qy = Math.Max(Math.Abs(v - 128) - 66, 0), box = Math.Sqrt(qx * qx + qy * qy) - 60;
                if (box > 0) continue;
                double lit = Math.Max(0, 1 - Math.Sqrt((u - 150) * (u - 150) + (v - 90) * (v - 90)) / 190);
                double r = 10 + 22 * lit, g = 11 + 24 * lit, b = 15 + 34 * lit;
                double dx = u - 128, dy = v - 128, d = Math.Sqrt(dx * dx + dy * dy);
                double turn = (Math.Atan2(dy, dx) / (2 * Math.PI) + 1.125) % 1; // zero at the upper right, clockwise
                int n = 0; while (turn > Sweep[n + 1, 0]) n++;
                double t = (turn - Sweep[n, 0]) / (Sweep[n + 1, 0] - Sweep[n, 0]);
                double cr = Over(Sweep[n, 1], Sweep[n + 1, 1], t), cg = Over(Sweep[n, 2], Sweep[n + 1, 2], t), cb = Over(Sweep[n, 3], Sweep[n + 1, 3], t);
                if (!tiny)
                {
                    double glow = .62 * Math.Exp(-Math.Max(0, d - sun) / 15) * (.6 + .4 * Math.Cos((turn) * 2 * Math.PI));
                    r += cr * glow; g += cg * glow; b += cb * glow;
                }
                double ring = Smooth(d - sun);
                r = Over(r, cr, ring); g = Over(g, cg, ring); b = Over(b, cb, ring);
                double shade = Smooth(Math.Sqrt((u - mx) * (u - mx) + (v - my) * (v - my)) - moon);
                r = Over(r, 5, shade); g = Over(g, 5, shade); b = Over(b, 8, shade);
                double f2 = (u - fx) * (u - fx) + (v - fy) * (v - fy), flare = tiny ? .75 * Math.Exp(-f2 / 500) : Math.Exp(-f2 / 190) + .38 * Math.Exp(-f2 / 1500);
                r += 255 * flare; g += 250 * flare; b += 238 * flare;
                double edge = Math.Max(0, 1 + box / (unit > 4 ? 0.01 : 2.4)) * .10; // hairline that separates the tile from a dark taskbar
                r += 255 * edge; g += 255 * edge; b += 255 * edge;
                R += Math.Min(255, r); G += Math.Min(255, g); B += Math.Min(255, b); A += 1;
            }
            if (A == 0) continue;
            int o = (y * size + x) * 4;
            px[o] = (byte)(B / A); px[o + 1] = (byte)(G / A); px[o + 2] = (byte)(R / A); px[o + 3] = (byte)(255 * A / (SS * SS));
        }
        return px;
    }

    public static byte[] Png(int size)
    {
        var px = Pixels(size);
        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var ms = new MemoryStream())
        {
            var l = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(px, 0, l.Scan0, px.Length); bmp.UnlockBits(l);
            bmp.Save(ms, ImageFormat.Png); return ms.ToArray();
        }
    }
}
"@
$ico = Join-Path $src 'app.ico'
$pngs = foreach ($s in 16, 20, 24, 32, 40, 48, 64, 128, 256) { [pscustomobject]@{ Size = $s; Data = $(if ($s -lt 256) { , [EclipseIcon]::Bmp($s) } else { , [EclipseIcon]::Png($s) }) } }
[IO.File]::WriteAllBytes((Join-Path $root 'docs\icon.png'), [EclipseIcon]::Png(512))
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

# Firefox extension: the same icon and one zip, ready for signing at addons.mozilla.org.
$ext = Join-Path $root 'firefox'
foreach ($s in 48, 128) { [IO.File]::WriteAllBytes("$ext\icon$s.png", [EclipseIcon]::Png($s)) }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = Join-Path $root 'Eclipse-SoundCloud.zip'
if (Test-Path $zip) { Remove-Item $zip }
$z = [IO.Compression.ZipFile]::Open($zip, 'Create')
foreach ($f in Get-ChildItem $ext -File) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $f.FullName, $f.Name) }
$z.Dispose()

$refs = 'System.dll', 'System.Core.dll', 'System.Security.dll', 'System.Web.Extensions.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Xaml.dll',
    'System.Runtime.dll', 'System.Runtime.InteropServices.WindowsRuntime.dll', 'System.Threading.Tasks.dll', 'System.Runtime.WindowsRuntime.dll',
    'WPF\PresentationFramework.dll', 'WPF\PresentationCore.dll', 'WPF\WindowsBase.dll', 'WPF\UIAutomationClient.dll', 'WPF\UIAutomationTypes.dll' | ForEach-Object { "/r:$fw\$_" }
$refs += 'Windows.Foundation.winmd', 'Windows.Media.winmd', 'Windows.Storage.winmd', 'Windows.Devices.winmd' | ForEach-Object { "/r:$wm\$_" }

& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /warn:4 `
    "/out:$root\Trio.exe" "/win32icon:$ico" "/win32manifest:$src\app.manifest" `
    "/res:$src\MainWindow.xaml,MainWindow.xaml" "/res:$ico,app.ico" $refs `
    (Get-ChildItem $src -Filter *.cs | ForEach-Object { $_.FullName })
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Get-Item "$root\Trio.exe" | Select-Object Name, Length
