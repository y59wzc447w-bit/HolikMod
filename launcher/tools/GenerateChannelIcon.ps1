$ErrorActionPreference = "Stop"

$channelAvatarUrl = "https://avatarsapi.com/youtube/%40HolikOriginal1?size=800"
$projectRoot = Resolve-Path (Join-Path $PSScriptRoot "../..")
$iconPath = Join-Path $projectRoot "launcher/HolikLauncher/HolikLauncher.ico"
$previewPath = Join-Path $projectRoot "artifacts/channel-avatar-preview.png"
$downloadPath = Join-Path $env:RUNNER_TEMP "holikoriginal1-avatar-source"

New-Item -ItemType Directory -Force -Path (Split-Path $iconPath -Parent) | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path $previewPath -Parent) | Out-Null

Write-Host "Downloading the public YouTube channel avatar for @HolikOriginal1..."
Invoke-WebRequest -Uri $channelAvatarUrl -OutFile $downloadPath -TimeoutSec 60 -Headers @{
    "User-Agent" = "HolikLauncher/0.1 (Windows app icon build)"
    "Accept" = "image/png,image/jpeg,image/webp,image/*"
}

$fileInfo = Get-Item $downloadPath
if ($fileInfo.Length -lt 1024) {
    throw "The channel avatar response is unexpectedly small ($($fileInfo.Length) bytes)."
}

Add-Type -AssemblyName System.Drawing
$sourceImage = [System.Drawing.Image]::FromFile($downloadPath)
try {
    if ($sourceImage.Width -lt 64 -or $sourceImage.Height -lt 64) {
        throw "The channel avatar is too small: $($sourceImage.Width)x$($sourceImage.Height)."
    }

    Write-Host "Retrieved channel avatar: $($sourceImage.Width)x$($sourceImage.Height), $($fileInfo.Length) bytes."

    $bitmap = [System.Drawing.Bitmap]::new(
        256,
        256,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb
    )
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.Clear([System.Drawing.Color]::Transparent)
            $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
            $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

            # YouTube avatars are square. Use a centered square crop if the source is not.
            $side = [Math]::Min($sourceImage.Width, $sourceImage.Height)
            $sourceX = [int](($sourceImage.Width - $side) / 2)
            $sourceY = [int](($sourceImage.Height - $side) / 2)
            $graphics.DrawImage(
                $sourceImage,
                [System.Drawing.Rectangle]::new(0, 0, 256, 256),
                $sourceX,
                $sourceY,
                $side,
                $side,
                [System.Drawing.GraphicsUnit]::Pixel
            )

            $bitmap.Save($previewPath, [System.Drawing.Imaging.ImageFormat]::Png)
        }
        finally {
            $graphics.Dispose()
        }

        $pngBytes = [System.IO.File]::ReadAllBytes($previewPath)
        $stream = [System.IO.MemoryStream]::new()
        try {
            $writer = [System.IO.BinaryWriter]::new($stream)
            try {
                # ICO header with one 256x256 PNG-compressed icon image.
                $writer.Write([UInt16]0)
                $writer.Write([UInt16]1)
                $writer.Write([UInt16]1)
                $writer.Write([Byte]0) # 0 represents 256 pixels
                $writer.Write([Byte]0) # 0 represents 256 pixels
                $writer.Write([Byte]0) # no palette
                $writer.Write([Byte]0)
                $writer.Write([UInt16]1)
                $writer.Write([UInt16]32)
                $writer.Write([UInt32]$pngBytes.Length)
                $writer.Write([UInt32]22)
                $writer.Write($pngBytes)
                $writer.Flush()
                [System.IO.File]::WriteAllBytes($iconPath, $stream.ToArray())
            }
            finally {
                $writer.Dispose()
            }
        }
        finally {
            $stream.Dispose()
        }
    }
    finally {
        $bitmap.Dispose()
    }
}
finally {
    $sourceImage.Dispose()
}

Write-Host "Wrote the HolikLauncher application icon from @HolikOriginal1 to $iconPath"
Write-Host "Avatar preview saved to $previewPath"
