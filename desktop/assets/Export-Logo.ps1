# Run with Windows PowerShell -STA after changing AppLogo in Main.xaml.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
$stream = [IO.File]::OpenRead((Join-Path $PSScriptRoot '..\Main.xaml'))
try {
    $window = [Windows.Markup.XamlReader]::Load($stream)
    $logo = $window.Resources['AppLogo']
    if (!$logo) { throw 'AppLogo drawing missing' }
} finally { $stream.Dispose() }

function Export-LogoFrame([int]$Size) {
    $visual = New-Object Windows.Media.DrawingVisual
    $context = $visual.RenderOpen()
    $context.DrawImage($logo, (New-Object Windows.Rect(0,0,$Size,$Size)))
    $context.Close()
    $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap($Size,$Size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $memory = New-Object IO.MemoryStream
    try {
        $encoder.Save($memory)
        return ,$memory.ToArray()
    } finally { $memory.Dispose() }
}

[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'SoundFilter.png'), (Export-LogoFrame 1024))
# ICO directory followed by a separately rendered PNG for each Windows display size.
$sizes = @(16,20,24,32,40,48,64,96,128,256)
$frames = @{}
$writer = New-Object IO.BinaryWriter([IO.File]::Create((Join-Path $PSScriptRoot 'SoundFilter.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($size in $sizes) {
        $frames[$size] = Export-LogoFrame $size
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$size].Length)
        $writer.Write([uint32]$offset)
        $offset += $frames[$size].Length
    }
    foreach ($size in $sizes) { $writer.Write([byte[]]$frames[$size]) }
} finally { $writer.Dispose() }
