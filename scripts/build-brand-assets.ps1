$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Drawing
$source=[System.Drawing.Image]::FromFile((Join-Path $PWD 'assets\brand\inkstone-logo.png'))
$sizes=@(16,24,32,48,64,128,256)
$frames=New-Object 'System.Collections.Generic.List[byte[]]'
try {
 foreach($size in $sizes){
  $bitmap=New-Object System.Drawing.Bitmap $size,$size
  $graphics=[System.Drawing.Graphics]::FromImage($bitmap)
  $graphics.Clear([System.Drawing.Color]::Transparent)
  $graphics.CompositingQuality=[System.Drawing.Drawing2D.CompositingQuality]::HighQuality
  $graphics.InterpolationMode=[System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
  $graphics.SmoothingMode=[System.Drawing.Drawing2D.SmoothingMode]::HighQuality
  $graphics.PixelOffsetMode=[System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
  $graphics.DrawImage($source,0,0,$size,$size)
  $stream=New-Object System.IO.MemoryStream
  $bitmap.Save($stream,[System.Drawing.Imaging.ImageFormat]::Png)
  $frames.Add($stream.ToArray())
  if($size -eq 256){[System.IO.File]::WriteAllBytes((Join-Path $PWD 'assets\brand\inkstone-logo-256.png'),$stream.ToArray())}
  $stream.Dispose();$graphics.Dispose();$bitmap.Dispose()
 }
 $file=[System.IO.File]::Create((Join-Path $PWD 'assets\brand\inkstone.ico'))
 $writer=New-Object System.IO.BinaryWriter $file
 try {
  $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$sizes.Count)
  $offset=6+16*$sizes.Count
  for($i=0;$i -lt $sizes.Count;$i++){
   $dimension=if($sizes[$i] -eq 256){0}else{$sizes[$i]}
   $writer.Write([byte]$dimension);$writer.Write([byte]$dimension);$writer.Write([byte]0);$writer.Write([byte]0)
   $writer.Write([uint16]1);$writer.Write([uint16]32);$writer.Write([uint32]$frames[$i].Length);$writer.Write([uint32]$offset)
   $offset+=$frames[$i].Length
  }
  foreach($frame in $frames){$writer.Write($frame)}
 }finally{$writer.Dispose()}
}finally{$source.Dispose()}
Write-Output 'Built Windows icon with 16, 24, 32, 48, 64, 128 and 256 pixel frames.'
