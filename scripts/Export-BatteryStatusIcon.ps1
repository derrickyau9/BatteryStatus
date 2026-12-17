#Requires -Version 5.1
# Regenerate the Windows icon and the live frames from the SVGs.
# Passing a PNG explicitly only packs that file into an ICO.
# Use -KeepPadding to retain the original canvas instead of fitting visible pixels.
param(
    [string]$Source,
    [string]$OutputPath = "$PSScriptRoot\..\assets\BatteryStatus.ico",
    [switch]$KeepPadding,
    [ValidateRange(1,255)][int]$AlphaThreshold = 8
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName WindowsBase, PresentationCore
$path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if ([IO.Path]::GetExtension($path) -ne '.ico') { throw 'Output must be an .ico file.' }
if (!$Source) {
    $toolDir = Join-Path $PSScriptRoot '..\artifacts\candidate\svgtools'
    $oldNodePath = $env:NODE_PATH
    try {
        $env:NODE_PATH = Join-Path $toolDir 'node_modules'
        & node (Join-Path $PSScriptRoot 'Render-BatteryIcons.cjs')
        if ($LASTEXITCODE -ne 0) { throw 'SVG export failed. See design/icon/README.md for the renderer setup.' }
    } finally { $env:NODE_PATH = $oldNodePath }
    $Source = Join-Path $toolDir 'static.png'
    $KeepPadding = $true
}
$sourcePath = (Resolve-Path -LiteralPath $Source).ProviderPath
if ($sourcePath -eq $path) { throw 'Source and output must be different files.' }

# Keep colors premultiplied through WIC resampling to avoid dark edge halos.
$file = [IO.File]::OpenRead($sourcePath)
try {
    $frame = [Windows.Media.Imaging.BitmapFrame]::Create($file, 'IgnoreColorProfile', 'OnLoad')
    $format = [Windows.Media.PixelFormats]::Pbgra32
    $image = [Windows.Media.Imaging.FormatConvertedBitmap]::new($frame, $format, $null, 0)
    $w = $image.PixelWidth
    $h = $image.PixelHeight
    $pixels = [byte[]]::new(4 * $w * $h)
    $image.CopyPixels($pixels, 4 * $w, 0)
} finally { $file.Dispose() }

$left = $top = 0
$right = $w
$bottom = $h
if (!$KeepPadding) {
    $left = $w
    $top = $h
    $right = $bottom = 0
    for ($y = 0; $y -lt $h; $y++) {
        $row = 4 * $y * $w + 3
        for ($x = 0; $x -lt $w -and $pixels[$row + 4 * $x] -lt $AlphaThreshold; $x++) {}
        if ($x -eq $w) { continue }
        $left = [Math]::Min($left, $x)
        $top = [Math]::Min($top, $y)
        $bottom = $y + 1
        for ($x = $w - 1; $x -ge $right -and $pixels[$row + 4 * $x] -lt $AlphaThreshold; $x--) {}
        $right = [Math]::Max($right, $x + 1)
    }
    if (!$bottom) { throw 'No visible pixels found at the requested alpha threshold.' }
}
$width = $right - $left
$height = $bottom - $top
$side = [Math]::Max($width, $height)
$square = [byte[]]::new(4 * $side * $side)
$start = (($side - $height) -shr 1) * $side + (($side - $width) -shr 1)
for ($y = 0; $y -lt $height; $y++) {
    [Buffer]::BlockCopy($pixels, 4 * (($top + $y) * $w + $left), $square, 4 * ($start + $y * $side), 4 * $width)
}
$master = [Windows.Media.Imaging.BitmapSource]::Create($side, $side, 96, 96, $format, $null, $square, 4 * $side)

# Framework 4.8 Icon.ToBitmap reads small PNG icon payloads as DIB pixels.
# Give it bottom-up BGRA DIBs with AND masks. Explorer uses PNG at 256 px.
function Write-IconDib($Bitmap, [int]$Size, [IO.Stream]$Output) {
    $stride = 4 * $Size
    $maskStride = 4 * [int][Math]::Ceiling($Size / 32)
    $bgra = [Windows.Media.Imaging.FormatConvertedBitmap]::new($Bitmap, [Windows.Media.PixelFormats]::Bgra32, $null, 0)
    $rgbaBytes = [byte[]]::new($stride * $Size)
    $bgra.CopyPixels($rgbaBytes, $stride, 0)
    $mask = [byte[]]::new($maskStride * $Size)
    $dib = [IO.BinaryWriter]::new($Output, [Text.Encoding]::UTF8, $true)
    try {
        $dib.Write([int]40)
        $dib.Write($Size)
        $dib.Write([int](2 * $Size))
        $dib.Write([uint16]1)
        $dib.Write([uint16]32)
        $dib.Write([byte[]]::new(24))
        for ($row = 0; $row -lt $Size; $row++) {
            $pos = ($Size - 1 - $row) * $stride
            $dib.Write($rgbaBytes, $pos, $stride)
            for ($col = 0; $col -lt $Size; $col++) {
                if ($rgbaBytes[$pos + 4 * $col + 3] -eq 0) {
                    $index = $row * $maskStride + ($col -shr 3)
                    $mask[$index] = $mask[$index] -bor (128 -shr ($col % 8))
                }
            }
        }
        $dib.Write($mask)
    } finally { $dib.Dispose() }
}
$sizes = 16,20,24,32,40,48,64,96,128,256
$stream = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($size in $sizes) {
        $transform = [Windows.Media.ScaleTransform]::new($size / $side, $size / $side)
        $scaled = [Windows.Media.Imaging.TransformedBitmap]::new($master, $transform)
        if ($scaled.PixelWidth -ne $size -or $scaled.PixelHeight -ne $size) { throw "Unexpected frame size at $size px." }
        $buffer = [IO.MemoryStream]::new()
        try {
            if ($size -eq 256) {
                $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
                $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($scaled))
                $png.Save($buffer)
            } else {
                Write-IconDib $scaled $size $buffer
            }
            $writer.Write([byte]($size % 256))
            $writer.Write([byte]($size % 256))
            $writer.Write([uint16]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$buffer.Length)
            $writer.Write([uint32]$offset)
            $entry = $stream.Position
            $stream.Position = $offset
            $buffer.WriteTo($stream)
            $offset = $stream.Position
            $stream.Position = $entry
        } finally { $buffer.Dispose() }
    }
    [IO.File]::WriteAllBytes($path, $stream.ToArray())
} finally { $writer.Dispose() }
Write-Output "Packed ${width}x${height} artwork from ${w}x${h} into $($sizes.Count) frames at $path"
