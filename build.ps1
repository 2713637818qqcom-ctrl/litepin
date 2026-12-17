$ErrorActionPreference = "Stop"

$netDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $netDir "csc.exe"
if (-not (Test-Path $csc)) {
    throw "Could not find .NET Framework 4.x compiler at $csc"
}

$winMeta = "C:\Windows\System32\WinMetadata"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$distDir = Join-Path $root "dist"
if (-not (Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir | Out-Null }

$outExe = Join-Path $distDir "LitePin.exe"
$sources = @(
    (Join-Path $root "src\NativeMethods.cs"),
    (Join-Path $root "src\Config.cs"),
    (Join-Path $root "src\UiTheme.cs"),
    (Join-Path $root "src\ScrollStitcher.cs"),
    (Join-Path $root "src\RapidOcrClient.cs"),
    (Join-Path $root "src\OcrService.cs"),
    (Join-Path $root "src\TranslateService.cs"),
    (Join-Path $root "src\OcrResultForm.cs"),
    (Join-Path $root "src\SettingsForm.cs"),
    (Join-Path $root "src\PinWindowForm.cs"),
    (Join-Path $root "src\LivePinWindowForm.cs"),
    (Join-Path $root "src\CaptureOverlayForm.cs"),
    (Join-Path $root "src\LongCaptureForm.cs"),
    (Join-Path $root "src\TrayAppContext.cs"),
    (Join-Path $root "src\Program.cs")
)

$refs = @(
    "/reference:System.dll",
    "/reference:System.Drawing.dll",
    "/reference:System.Windows.Forms.dll",
    "/reference:System.Web.Extensions.dll",
    "/reference:$netDir\System.Runtime.dll",
    "/reference:$netDir\System.Runtime.WindowsRuntime.dll",
    "/reference:$winMeta\Windows.Foundation.winmd",
    "/reference:$winMeta\Windows.Globalization.winmd",
    "/reference:$winMeta\Windows.Graphics.winmd",
    "/reference:$winMeta\Windows.Media.winmd",
    "/reference:$winMeta\Windows.Storage.winmd"
)

$argsList = @(
    "/nologo",
    "/target:winexe",
    "/platform:anycpu",
    "/optimize+",
    "/out:$outExe"
) + $refs + $sources

Write-Host "Building LitePin.exe..."
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Copy-Item -Path (Join-Path $root "src\ocr_worker.py") -Destination (Join-Path $distDir "ocr_worker.py") -Force

$sizeKb = [Math]::Round((Get-Item $outExe).Length / 1KB, 1)
Write-Host "Build succeeded: $outExe ($sizeKb KB)"
