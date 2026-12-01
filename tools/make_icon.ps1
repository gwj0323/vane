param([string]$OutDir = (Join-Path $PSScriptRoot 'icon_out'))
# OpenGCC 应用图标生成器 —— 方案 B「极简仪表弧」
# 深色超椭圆底 + 灰色轨道 + 橙色进度弧 + 中心白点。按尺寸原生绘制（≤24px 时加粗线条、去掉边距），
# 输出各尺寸 PNG 与多尺寸 AppIcon.ico（PNG 压缩条目）。
# 用法：& .\tools\make_icon.ps1 -OutDir .\tools\icon_out
#       然后把 AppIcon.ico 与 icon_256.png（改名 AppIcon.png）复制到 src\OpenGCC.App\Assets\
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function C([int]$a, [int]$r, [int]$g, [int]$b) { [System.Drawing.Color]::FromArgb($a, $r, $g, $b) }
function PF([double]$x, [double]$y) { New-Object System.Drawing.PointF ([float]$x), ([float]$y) }

# 超椭圆（squircle）：|x|^n + |y|^n = 1，n=5 接近现代系统图标的圆角
function New-Squircle([double]$x, [double]$y, [double]$s, [double]$n = 5.0) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $pts = New-Object System.Collections.Generic.List[System.Drawing.PointF]
  $cx = $x + $s / 2; $cy = $y + $s / 2; $r = $s / 2
  for ($i = 0; $i -lt 360; $i++) {
    $t = $i * [Math]::PI / 180
    $c = [Math]::Cos($t); $sn = [Math]::Sin($t)
    $pts.Add((PF ($cx + $r * [Math]::Sign($c) * [Math]::Pow([Math]::Abs($c), 2 / $n)) ($cy + $r * [Math]::Sign($sn) * [Math]::Pow([Math]::Abs($sn), 2 / $n))))
  }
  $p.AddPolygon($pts.ToArray())
  return $p
}

function Draw-Icon([int]$S) {
  $bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
  $g.Clear([System.Drawing.Color]::Transparent)

  $small = $S -le 24
  $p = if ($small) { 0.0 } else { $S * 0.06 }
  $b = $S - 2 * $p
  $cx = $S / 2; $cy = $S / 2

  # 背景：自上而下的深灰渐变
  $sq = New-Squircle $p $p $b
  $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush (PF $p $p), (PF $p ($p + $b)), (C 255 38 40 46), (C 255 16 17 20)
  $g.FillPath($bg, $sq)

  # 仪表：270° 轨道（底部开口）+ 约 200° 的橙色进度弧
  $r = $b * 0.30
  $w = $b * $(if ($small) { 0.15 } else { 0.095 })
  $rect = New-Object System.Drawing.RectangleF ([float]($cx - $r)), ([float]($cy - $r)), ([float]($r * 2)), ([float]($r * 2))

  $track = New-Object System.Drawing.Pen (C 50 255 255 255), ([float]$w)
  $track.StartCap = 'Round'; $track.EndCap = 'Round'
  $g.DrawArc($track, $rect, 135, 270)

  $arcBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, (C 255 255 160 80), (C 255 255 84 0), 90.0
  $arcBrush.WrapMode = [System.Drawing.Drawing2D.WrapMode]::TileFlipXY   # 避免圆头端点处出现色带断层
  $arc = New-Object System.Drawing.Pen $arcBrush, ([float]$w)
  $arc.StartCap = 'Round'; $arc.EndCap = 'Round'
  $g.DrawArc($arc, $rect, 135, 200)

  # 中心白点
  $d = $b * 0.10
  $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)), [float]($cx - $d), [float]($cy - $d), [float]($d * 2), [float]($d * 2))

  $g.Dispose()
  return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngBytes = @{}
foreach ($s in $sizes) {
  $bmp = Draw-Icon $s
  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  $pngBytes[$s] = $ms.ToArray()
  $bmp.Save((Join-Path $OutDir "icon_$s.png"), [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
}
$big = Draw-Icon 512
$big.Save((Join-Path $OutDir 'icon_512.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$big.Dispose()

# 打包 ICO：ICONDIR + ICONDIRENTRY[] + PNG 数据（256 尺寸在目录中记为 0）
$icoPath = Join-Path $OutDir 'AppIcon.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($s in $sizes) {
  $data = $pngBytes[$s]
  $dim = if ($s -ge 256) { 0 } else { $s }
  $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
  $bw.Write([UInt16]1); $bw.Write([UInt16]32)
  $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
  $offset += $data.Length
}
foreach ($s in $sizes) { $bw.Write($pngBytes[$s]) }
$bw.Close()
"ICO: $icoPath ($((Get-Item $icoPath).Length) bytes)"
