param(
    [string]$CliPath = (Join-Path (Split-Path -Parent $PSScriptRoot) "artifacts\win-x64\dvfolio\dvfolio.exe")
)

$ErrorActionPreference = "Stop"
if (-not (Test-Path $CliPath)) {
    throw "Published CLI not found: $CliPath"
}

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ("dvfolio-smoke-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $temp -Force | Out-Null
try {
    Add-Type -AssemblyName System.Drawing
    $image = Join-Path $temp "page.png"
    $bitmap = New-Object System.Drawing.Bitmap 1000, 300
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.Clear([System.Drawing.Color]::White)
    $font = New-Object System.Drawing.Font("Arial", 48)
    $graphics.DrawString("HELLO DVUFOLIO", $font, [System.Drawing.Brushes]::Black, 40, 110)
    $graphics.Dispose()
    $font.Dispose()
    $bitmap.Save($image, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()

    $archive = Join-Path $temp "out.djvu"
    Write-Host "doctor"
    & $CliPath doctor | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "doctor failed" }

    Write-Host "create from PNG"
    & $CliPath create $archive $image --profile auto --json | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $archive)) { throw "create failed" }

    Write-Host "tree"
    & $CliPath tree $archive --json | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "tree failed" }

    Write-Host "extract PNG"
    $extractDir = Join-Path $temp "extract"
    & $CliPath extract $archive --out $extractDir --format png --json | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "extract failed" }
    if (-not (Get-ChildItem $extractDir -Recurse -Filter "*.png" | Select-Object -First 1)) {
        throw "extract produced no PNG"
    }

    Write-Host "export PDF"
    $pdf = Join-Path $temp "out.pdf"
    & $CliPath export-pdf $archive $pdf | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $pdf)) { throw "export-pdf failed" }

    Write-Host "OCR"
    & $CliPath ocr $archive --lang rus+eng | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "ocr failed" }

    Write-Host "Smoke test passed: $archive"
} finally {
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}
