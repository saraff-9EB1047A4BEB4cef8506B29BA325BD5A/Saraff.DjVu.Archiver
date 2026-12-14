param(
    [string]$SourceRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) "artifacts\win-x64"),
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA "SARAFF\DjVuFolio"),
    [switch]$AddToPath,
    [switch]$NoIntegration
)

$ErrorActionPreference = "Stop"
$appSource = Join-Path $SourceRoot "DjVuFolio"
$cliSource = Join-Path $SourceRoot "dvfolio"
if (-not (Test-Path (Join-Path $appSource "DjVuFolio.exe"))) {
    throw "Published App not found: $appSource. Run scripts\publish.ps1 first."
}
if (-not (Test-Path (Join-Path $cliSource "dvfolio.exe"))) {
    throw "Published CLI not found: $cliSource."
}

New-Item -ItemType Directory -Path $InstallRoot -Force | Out-Null
$appTarget = Join-Path $InstallRoot "DjVuFolio"
$cliTarget = Join-Path $InstallRoot "dvfolio"
Remove-Item $appTarget -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $cliTarget -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item $appSource $appTarget -Recurse -Force
Copy-Item $cliSource $cliTarget -Recurse -Force
foreach ($file in @("README.md", "LICENSE", "THIRD-PARTY-NOTICES.md", "USER-GUIDE.md")) {
    $source = Join-Path $SourceRoot $file
    if (Test-Path $source) {
        Copy-Item $source (Join-Path $InstallRoot $file) -Force
    }
}

$startMenu = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
New-Item -ItemType Directory -Path $startMenu -Force | Out-Null
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path $startMenu "SARAFF DjVuFolio.lnk"))
$shortcut.TargetPath = Join-Path $appTarget "DjVuFolio.exe"
$shortcut.WorkingDirectory = $appTarget
$shortcut.Description = "SARAFF DjVuFolio"
$shortcut.Save()

if ($AddToPath) {
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    $cliDir = $cliTarget
    if (($userPath -split ';') -notcontains $cliDir) {
        $newPath = if ([string]::IsNullOrWhiteSpace($userPath)) { $cliDir } else { $userPath + ";" + $cliDir }
        [Environment]::SetEnvironmentVariable("Path", $newPath, "User")
    }
}

if (-not $NoIntegration) {
    $cliExe = Join-Path $cliTarget "dvfolio.exe"
    $appExe = Join-Path $appTarget "DjVuFolio.exe"
    & $cliExe integrate install --app $appExe
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Не удалось зарегистрировать интеграцию с системой (код $LASTEXITCODE)."
    }
}

Write-Host "Installed to: $InstallRoot"
Write-Host "App: $(Join-Path $appTarget 'DjVuFolio.exe')"
Write-Host "CLI: $(Join-Path $cliTarget 'dvfolio.exe')"
if ($NoIntegration) {
    Write-Host "System integration skipped (-NoIntegration)."
} else {
    Write-Host "Explorer context menu and .djvu association registered for current user."
}
