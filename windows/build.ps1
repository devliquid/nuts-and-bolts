# Builds NutsAndBolts.exe with the C# compiler that ships with Windows (.NET Framework 4.8).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root 'src'
$out  = Join-Path (Split-Path -Parent $root) 'NutsAndBolts.exe'
$ico  = Join-Path $src 'app.ico'

# --- generate the hex-nut icon (PNG-compressed .ico, 256 px) ---
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap 256, 256
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.Clear([System.Drawing.Color]::Transparent)
$pts = New-Object 'System.Drawing.PointF[]' 6
for ($i = 0; $i -lt 6; $i++) { $a = [Math]::PI / 180 * 60 * $i; $pts[$i] = New-Object System.Drawing.PointF ([float](128 + 120 * [Math]::Cos($a))), ([float](128 + 120 * [Math]::Sin($a))) }
$rect = New-Object System.Drawing.RectangleF 0, 0, 256, 256
$lg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 176, 66)), ([System.Drawing.Color]::FromArgb(190, 86, 4)), 60
$g.FillPolygon($lg, $pts)
$g.DrawPolygon((New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(120, 50, 0)), 8), $pts)
$g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(17, 19, 23))), 73, 73, 110, 110)
$g.DrawEllipse((New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 160, 60)), 6), 73, 73, 110, 110)
$g.Dispose()
$ms = New-Object System.IO.MemoryStream
$bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
$png = $ms.ToArray()
$fs = [System.IO.File]::Create($ico)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]1)
$w.Write([Byte]0); $w.Write([Byte]0); $w.Write([Byte]0); $w.Write([Byte]0)
$w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$png.Length); $w.Write([UInt32]22)
$w.Write($png); $w.Close()

# --- compile ---
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$files = Get-ChildItem $src -Filter *.cs | ForEach-Object { $_.FullName }
& $csc /nologo /target:winexe /platform:anycpu /unsafe /optimize+ /nowarn:0649 `
    "/out:$out" "/win32manifest:$(Join-Path $src 'app.manifest')" "/win32icon:$ico" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll /r:System.Numerics.dll `
    $files
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Write-Host "Built $out"

