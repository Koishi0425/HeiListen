# Rasterize the waveform glyph for the Windows title bar and notification area.
Add-Type -AssemblyName System.Drawing
$frames = foreach ($size in (16,20,24,32,40,48,64,128,256)) {
    $bitmap = [Drawing.Bitmap]::new($size,$size)
    $g = [Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform($size/64.0,$size/64.0)
    $outline = [Drawing.Drawing2D.GraphicsPath]::new()
    $outline.AddArc(1,1,32,32,180,90)
    $outline.AddArc(31,1,32,32,270,90)
    $outline.AddArc(31,31,32,32,0,90)
    $outline.AddArc(1,31,32,32,90,90)
    $outline.CloseFigure()
    $gradient = [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,64,64),[Drawing.Color]::FromArgb(137,124,255),[Drawing.Color]::FromArgb(68,55,200),55)
    $g.FillPath($gradient,$outline)
    $pen=[Drawing.Pen]::new([Drawing.Color]::White,5.2)
    $pen.StartCap='Round'
    $pen.EndCap='Round'
    foreach ($i in 0..4) {
        $h = (4,12,19,9,4)[$i]
        $x = 12 + $i * 10
        $g.DrawLine($pen, $x, (32-$h), $x, (32+$h))
    }
    $png = [IO.MemoryStream]::new()
    $bitmap.Save($png, [Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{Size=$size;Bytes=$png.ToArray()}
    $png.Dispose()
    $g.Dispose()
    $pen.Dispose()
    $gradient.Dispose()
    $outline.Dispose()
    $bitmap.Dispose()
}
$icon = [System.IO.BinaryWriter]::new([System.IO.File]::Create((Join-Path $PSScriptRoot '../src/Desktop/App.ico')))
try {
    $icon.Write([uint16]0)
    $icon.Write([uint16]1)
    $icon.Write([uint16]$frames.Count)
    $offset=6+16*$frames.Count
    foreach ($frame in $frames) {
        $icon.Write([byte]($frame.Size % 256))
        $icon.Write([byte]($frame.Size % 256))
        $icon.Write([uint16]0)
        $icon.Write([uint16]1)
        $icon.Write([uint16]32)
        $icon.Write([int]$frame.Bytes.Length)
        $icon.Write([int]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) { $icon.Write([byte[]]$frame.Bytes) }
} finally { $icon.Dispose() }
