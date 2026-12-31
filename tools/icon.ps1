$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$output=Join-Path (Split-Path $PSScriptRoot -Parent) 'ui\Pulse.ico'
$sizes=@(16,20,24,32,40,48,64,128,256)
$images=[System.Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $bmp=[System.Drawing.Bitmap]::new($size,$size)
    $g=[System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode=[System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.ScaleTransform($size/64.0,$size/64.0)
    $bg=[System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(20,48,46))
    $line=[System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(99,236,188),5.6)
    $line.LineJoin='Round'
    $line.StartCap='Round'
    $line.EndCap='Round'
    $shape=[System.Drawing.Drawing2D.GraphicsPath]::new()
    $shape.AddArc(1,1,32,32,180,90)
    $shape.AddArc(30,1,32,32,270,90)
    $shape.AddArc(30,30,32,32,0,90)
    $shape.AddArc(1,30,32,32,90,90)
    $shape.CloseFigure()
    $g.FillPath($bg,$shape)
    $g.DrawLines($line,[System.Drawing.Point[]]@([System.Drawing.Point]::new(9,34),[System.Drawing.Point]::new(19,34),
      [System.Drawing.Point]::new(26,14),[System.Drawing.Point]::new(36,49),[System.Drawing.Point]::new(44,30),[System.Drawing.Point]::new(54,30)))
    $buf=[IO.MemoryStream]::new()
    $bmp.Save($buf,[System.Drawing.Imaging.ImageFormat]::Png)
    $images.Add($buf.ToArray())
    foreach ($item in @($buf,$shape,$line,$bg,$g,$bmp)) {$item.Dispose()}
}
$writer=[IO.BinaryWriter]::new([IO.File]::Create($output))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $pos=6+16*$sizes.Count
    for ($i=0;$i -lt $sizes.Count;$i++) {
        $dim=[byte]($sizes[$i] % 256)
        $writer.Write($dim)
        $writer.Write($dim)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$images[$i].Length)
        $writer.Write([int]$pos)
        $pos+=$images[$i].Length
    }
    foreach ($image in $images) {$writer.Write($image)}
} finally {
    $writer.Dispose()
}
