# Dessine l'icone (lettre i : une feuille surmontee d'une goutte d'encre) aux tailles utiles.
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
function New-Icon([int]$n) {
  $b = New-Object Drawing.Bitmap $n,$n,([Drawing.Imaging.PixelFormat]::Format32bppArgb); $g=[Drawing.Graphics]::FromImage($b)
  $g.SmoothingMode='AntiAlias'; $g.PixelOffsetMode='HighQuality'; $g.ScaleTransform($n/64.0,$n/64.0)
  function RR($x,$y,$w,$h,$r){ $p=New-Object Drawing.Drawing2D.GraphicsPath; $d=2*$r; $p.AddArc($x,$y,$d,$d,180,90); $p.AddArc($x+$w-$d,$y,$d,$d,270,90); $p.AddArc($x+$w-$d,$y+$h-$d,$d,$d,0,90); $p.AddArc($x,$y+$h-$d,$d,$d,90,90); $p.CloseFigure(); $p }
  $bg=New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.PointF 0,0),(New-Object Drawing.PointF 0,64),([Drawing.Color]::FromArgb(255,27,36,48)),([Drawing.Color]::FromArgb(255,14,19,26))
  $g.FillPath($bg,(RR 1 1 62 62 15))
  # feuille
  $s=New-Object Drawing.Drawing2D.GraphicsPath; $s.AddPolygon([Drawing.PointF[]]@((New-Object Drawing.PointF 22,27),(New-Object Drawing.PointF 35,27),(New-Object Drawing.PointF 42,34),(New-Object Drawing.PointF 42,54),(New-Object Drawing.PointF 22,54)))
  $g.FillPath([Drawing.Brushes]::White,$s)
  $g.FillPolygon((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255,214,0,110))),[Drawing.PointF[]]@((New-Object Drawing.PointF 35,27),(New-Object Drawing.PointF 35,34),(New-Object Drawing.PointF 42,34)))
  # goutte
  $d=New-Object Drawing.Drawing2D.GraphicsPath; $d.AddBezier(32,7,37,13,38.5,15,38.5,17.5); $d.AddArc(25.5,11,13,13,0,180); $d.AddBezier(25.5,17.5,25.5,15,27,13,32,7); $d.CloseFigure()
  $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255,0,176,226))),$d)
  $g.Dispose(); $b
}
$site="$root\src\Imprelia.Core\Web\site"
foreach($n in 48,128,512){ $i=New-Icon $n; $i.Save("$site\icone-$n.png",[Drawing.Imaging.ImageFormat]::Png); $i.Dispose() }
$sizes=16,20,24,32,40,48,64,128,256; $data=@(); foreach($n in $sizes){ $i=New-Icon $n; $m=New-Object IO.MemoryStream; $i.Save($m,[Drawing.Imaging.ImageFormat]::Png); $data+=,($m.ToArray()); $i.Dispose() }
$o=New-Object IO.MemoryStream; $w=New-Object IO.BinaryWriter $o; $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count); $off=6+16*$sizes.Count
for($k=0;$k -lt $sizes.Count;$k++){ $z=[byte]($sizes[$k] % 256); $w.Write($z); $w.Write($z); $w.Write([byte]0); $w.Write([byte]0); $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$data[$k].Length); $w.Write([int]$off); $off+=$data[$k].Length }
foreach($d in $data){ $w.Write($d) }; [IO.File]::WriteAllBytes("$root\src\Shared\imprelia.ico",$o.ToArray())
