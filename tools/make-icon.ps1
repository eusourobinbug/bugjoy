# Gera o ícone do BUGjoy (logo Bug: quadrado vermelho, olhos azuis, sorriso vermelho) em .ico multi-tamanho.
param([Parameter(Mandatory)][string]$Out)
Add-Type -AssemblyName System.Drawing

function New-Frame([int]$size) {
    $bmp = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([Drawing.Color]::Transparent)
    $s = $size / 34.0
    $bg = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 7, 9, 15))
    $red = [Drawing.Color]::FromArgb(255, 255, 46, 69)
    $blue = [Drawing.Color]::FromArgb(255, 58, 168, 255)
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $r = 9 * $s; $x = 1.2 * $s; $w = 31.6 * $s
    $path.AddArc($x, $x, 2*$r, 2*$r, 180, 90); $path.AddArc($x+$w-2*$r, $x, 2*$r, 2*$r, 270, 90)
    $path.AddArc($x+$w-2*$r, $x+$w-2*$r, 2*$r, 2*$r, 0, 90); $path.AddArc($x, $x+$w-2*$r, 2*$r, 2*$r, 90, 90)
    $path.CloseFigure()
    $g.FillPath($bg, $path)
    $pen = New-Object Drawing.Pen $red, ([Math]::Max(1.5, 2.2 * $s))
    $g.DrawPath($pen, $path)
    $eye = New-Object Drawing.Pen $blue, (2.8 * $s); $eye.StartCap = 'Round'; $eye.EndCap = 'Round'
    $g.DrawLine($eye, 10*$s, 14*$s, 13*$s, 14*$s); $g.DrawLine($eye, 21*$s, 14*$s, 24*$s, 14*$s)
    $smile = New-Object Drawing.Pen $red, (2.8 * $s); $smile.StartCap = 'Round'; $smile.EndCap = 'Round'
    $g.DrawBezier($smile, 10*$s, 20*$s, 13*$s, 24.5*$s, 21*$s, 24.5*$s, 24*$s, 20*$s)
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$frames = $sizes | ForEach-Object { ,(New-Frame $_) }
$fs = [IO.File]::Create($Out)
$bw = New-Object IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $b = if ($sz -ge 256) { 0 } else { $sz }
    $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$frames[$i].Length); $bw.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($f in $frames) { $bw.Write($f) }
$bw.Close()
