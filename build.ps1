param(
    [string]$OutDir = $PSScriptRoot,
    [string]$SdkDir = "",
    [string]$WebView2Version = "1.0.2903.40",
    [switch]$Package
)

$ErrorActionPreference = "Stop"

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "C# compiler not found at $csc"
}

$srcFile = Join-Path $PSScriptRoot "src\Program.cs"
$importerFile = Join-Path $PSScriptRoot "src\EdgeImporter.cs"
$icoFile = Join-Path $PSScriptRoot "src\app.ico"

# Generate a clean minimal dark pie icon if missing
if (-not (Test-Path $icoFile)) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap 64, 64
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    # Dark circular badge
    $bgBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 24, 26, 32))
    $g.FillEllipse($bgBrush, 2, 2, 60, 60)

    # Subtle ring border
    $ringPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 72, 78, 92), 2)
    $g.DrawEllipse($ringPen, 3, 3, 58, 58)

    # Pie body (three-quarter slice in clean cyan-blue)
    $pieBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 86, 156, 214))
    $g.FillPie($pieBrush, 11, 11, 42, 42, 35, 275)

    # Detached pie wedge (warm accent)
    $wedgeBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 224, 155, 76))
    $g.FillPie($wedgeBrush, 15, 9, 42, 42, -45, 75)

    $g.Dispose()
    $bgBrush.Dispose()
    $ringPen.Dispose()
    $pieBrush.Dispose()
    $wedgeBrush.Dispose()

    # Save PNG inside ICO container (Vista+ standard 64x64 PNG-in-ICO)
    $pngStream = New-Object System.IO.MemoryStream
    $bmp.Save($pngStream, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngBytes = $pngStream.ToArray()
    $pngStream.Dispose()
    $bmp.Dispose()

    $icoStream = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $icoStream
    $bw.Write([UInt16]0)               # Reserved
    $bw.Write([UInt16]1)               # Type: ICO
    $bw.Write([UInt16]1)               # Image count
    $bw.Write([Byte]64)                # Width
    $bw.Write([Byte]64)                # Height
    $bw.Write([Byte]0)                 # Color count
    $bw.Write([Byte]0)                 # Reserved
    $bw.Write([UInt16]1)               # Color planes
    $bw.Write([UInt16]32)              # Bits per pixel
    $bw.Write([UInt32]$pngBytes.Length)# Size of image data
    $bw.Write([UInt32]22)              # Offset (6 + 16)
    $bw.Write($pngBytes)
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($icoFile, $icoStream.ToArray())
    $bw.Dispose()
    $icoStream.Dispose()
}

# Locate WebView2 SDK assemblies
$coreDll = Join-Path $OutDir "Microsoft.Web.WebView2.Core.dll"
$winFormsDll = Join-Path $OutDir "Microsoft.Web.WebView2.WinForms.dll"
$loaderDll = Join-Path $OutDir "WebView2Loader.dll"

if ($SdkDir -ne "" -and (Test-Path $SdkDir)) {
    Copy-Item (Join-Path $SdkDir "lib\net462\Microsoft.Web.WebView2.Core.dll") $coreDll -Force
    Copy-Item (Join-Path $SdkDir "lib\net462\Microsoft.Web.WebView2.WinForms.dll") $winFormsDll -Force
    Copy-Item (Join-Path $SdkDir "runtimes\win-x64\native\WebView2Loader.dll") $loaderDll -Force
}

if (-not (Test-Path $coreDll) -or -not (Test-Path $winFormsDll) -or -not (Test-Path $loaderDll)) {
    Write-Host "WebView2 SDK DLLs not found in $OutDir - downloading Microsoft.Web.WebView2 $WebView2Version from NuGet..."
    $tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("wv2-sdk-" + [System.Guid]::NewGuid().ToString("N"))
    $nupkgZip = Join-Path $tempRoot "webview2.zip"
    $extractDir = Join-Path $tempRoot "pkg"
    New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $nugetUrl = "https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/$WebView2Version"
        Invoke-WebRequest -Uri $nugetUrl -OutFile $nupkgZip -UseBasicParsing
        Expand-Archive -Path $nupkgZip -DestinationPath $extractDir -Force
        Copy-Item (Join-Path $extractDir "lib\net462\Microsoft.Web.WebView2.Core.dll") $coreDll -Force
        Copy-Item (Join-Path $extractDir "lib\net462\Microsoft.Web.WebView2.WinForms.dll") $winFormsDll -Force
        Copy-Item (Join-Path $extractDir "runtimes\win-x64\native\WebView2Loader.dll") $loaderDll -Force
    }
    finally {
        if (Test-Path $tempRoot) {
            Remove-Item $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

if (-not (Test-Path $coreDll) -or -not (Test-Path $winFormsDll) -or -not (Test-Path $loaderDll)) {
    throw "Missing WebView2 DLLs in $OutDir. Pass -SdkDir pointing to an extracted Microsoft.Web.WebView2 NuGet package."
}

$outExe = Join-Path $OutDir "ComfyUIPieBrowser.exe"

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/win32icon:$icoFile",
    "/out:$outExe",
    "/reference:System.dll",
    "/reference:System.Core.dll",
    "/reference:System.Drawing.dll",
    "/reference:System.Windows.Forms.dll",
    "/reference:System.Runtime.Serialization.dll",
    "/reference:$coreDll",
    "/reference:$winFormsDll",
    $srcFile,
    $importerFile
)

Write-Host "Compiling $outExe ..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $outExe"

if ($Package) {
    $distDir = Join-Path $PSScriptRoot "dist"
    $stageDir = Join-Path $distDir "ComfyUI-Pie-Browser"
    $zipPath = Join-Path $distDir "ComfyUI-Pie-Browser-Portable.zip"

    if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

    Copy-Item $outExe $stageDir -Force
    Copy-Item $coreDll $stageDir -Force
    Copy-Item $winFormsDll $stageDir -Force
    Copy-Item $loaderDll $stageDir -Force
    Copy-Item (Join-Path $PSScriptRoot "Import-Edge-Settings.bat") $stageDir -Force
    Copy-Item (Join-Path $PSScriptRoot "README.md") $stageDir -Force
    if (Test-Path (Join-Path $PSScriptRoot "LICENSE")) {
        Copy-Item (Join-Path $PSScriptRoot "LICENSE") $stageDir -Force
    }
    if (Test-Path (Join-Path $PSScriptRoot "config.example.json")) {
        Copy-Item (Join-Path $PSScriptRoot "config.example.json") (Join-Path $stageDir "config.json") -Force
    }

    Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $zipPath -Force
    Remove-Item $stageDir -Recurse -Force
    Write-Host "Packaged portable release: $zipPath"
}
