$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
Set-Location $PSScriptRoot
$family = New-Object Drawing.FontFamily 'Arial'
try { $preferred=New-Object Drawing.FontFamily 'Helvetica' -ErrorAction Stop; $family.Dispose(); $family=$preferred } catch {}
$bitmap=New-Object Drawing.Bitmap 400,168
$g=[Drawing.Graphics]::FromImage($bitmap)
$g.SmoothingMode='AntiAlias'
$path=New-Object Drawing.Drawing2D.GraphicsPath
$path.AddString('FHR',$family,[int][Drawing.FontStyle]::Bold,145,(New-Object Drawing.Point 0,0),[Drawing.StringFormat]::GenericTypographic)
$bounds=$path.GetBounds()
$matrix=New-Object Drawing.Drawing2D.Matrix
$matrix.Translate((400-$bounds.Width)/2-$bounds.X-6,(168-$bounds.Height)/2-$bounds.Y-6)
$path.Transform($matrix)
$side=New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#cb5589'))
$face=New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#fff7fb'))
for($d=10;$d -ge 0;$d--){$g.ResetTransform();$g.TranslateTransform($d,$d);$brush=if($d){$side}else{$face};$g.FillPath($brush,$path)}
$bitmap.Save((Join-Path $PSScriptRoot 'fhr.png'),[Drawing.Imaging.ImageFormat]::Png)
$icon=New-Object Drawing.Bitmap 256,256
$ig=[Drawing.Graphics]::FromImage($icon)
$ig.Clear([Drawing.ColorTranslator]::FromHtml('#13254e'))
$ig.InterpolationMode='HighQualityBicubic'
$ig.DrawImage($bitmap,0,68,256,108)
$bytes=New-Object IO.MemoryStream
$icon.Save($bytes,[Drawing.Imaging.ImageFormat]::Png)
$writer=New-Object IO.BinaryWriter ([IO.File]::Create((Join-Path $PSScriptRoot 'fhr.ico')))
foreach($v in 0,1,1){$writer.Write([uint16]$v)}
$writer.Write([uint32]0);$writer.Write([uint16]1);$writer.Write([uint16]32)
$writer.Write([uint32]$bytes.Length);$writer.Write([uint32]22);$writer.Write($bytes.ToArray())
$writer.Dispose();$bytes.Dispose();$ig.Dispose();$icon.Dispose();$face.Dispose();$side.Dispose();$path.Dispose();$matrix.Dispose();$g.Dispose();$bitmap.Dispose();$family.Dispose()

