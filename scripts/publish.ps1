param(
    [ValidateSet("win-x64", "linux-x64")]
    [string]$Runtime = "win-x64",
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SelfContained,
    [switch]$SingleFile,
    [string]$OutputRoot = "artifacts",
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"

function Join-PathParts {
    param(
        [string]$Base,
        [string[]]$Parts
    )
    $result = $Base
    foreach ($part in $Parts) {
        $result = Join-Path $result $part
    }
    return $result
}

$root = Split-Path -Parent $PSScriptRoot
$appProject = Join-PathParts $root @("src", "Saraff.DjVu.Archiver.App", "Saraff.DjVu.Archiver.App.csproj")
$cliProject = Join-PathParts $root @("src", "Saraff.DjVu.Archiver.Cli", "Saraff.DjVu.Archiver.Cli.csproj")
$hostProject = Join-PathParts $root @("src", "Saraff.DjVu.Archiver.Scanning.Twain.Host", "Saraff.DjVu.Archiver.Scanning.Twain.Host.csproj")
$output = Join-PathParts $root @($OutputRoot, $Runtime)
$appOut = Join-Path $output "DjVuFolio"
$cliOut = Join-Path $output "dvfolio"

if (Test-Path $output) {
    Remove-Item -LiteralPath $output -Recurse -Force
}

New-Item -ItemType Directory -Path $appOut -Force | Out-Null
New-Item -ItemType Directory -Path $cliOut -Force | Out-Null

$isWindowsRuntime = $Runtime -like "win-*"
$appFramework = if ($isWindowsRuntime) { "net10.0-windows" } else { "net10.0" }
$cliFramework = if ($isWindowsRuntime) { "net10.0-windows" } else { "net10.0" }
$selfContainedValue = if ($SelfContained) { "true" } else { "false" }
$singleFileValue = if ($SingleFile) { "true" } else { "false" }
$common = @(
    "-c", $Configuration,
    "-r", $Runtime,
    "--self-contained", $selfContainedValue,
    "-p:PublishSingleFile=$singleFileValue",
    "-p:IncludeNativeLibrariesForSelfExtract=true"
)
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $common += @("-p:Version=$Version")
}

Write-Host "Publishing SARAFF DjVuFolio ($Runtime, $Configuration)..."
& dotnet publish $appProject -f $appFramework @common -o $appOut
if ($LASTEXITCODE -ne 0) { throw "App publish failed." }

& dotnet publish $cliProject -f $cliFramework @common -o $cliOut
if ($LASTEXITCODE -ne 0) { throw "CLI publish failed." }

if ($isWindowsRuntime -and $Runtime -eq "win-x64") {
    $hostsRoot = Join-PathParts $appOut @("hosts", "twain-aux")
    New-Item -ItemType Directory -Path $hostsRoot -Force | Out-Null
    foreach ($architecture in @("x64", "x86")) {
        foreach ($hostVersion in @(
            @{ Tfm = "net10.0-windows"; Name = "net10" },
            @{ Tfm = "net8.0-windows"; Name = "net8" })) {
            $destination = Join-PathParts $hostsRoot @($hostVersion.Name, $architecture)
            & dotnet publish $hostProject -f $hostVersion.Tfm -c $Configuration -r "win-$architecture" --self-contained false -o $destination
            if ($LASTEXITCODE -ne 0) { throw "TwainAux host publish failed ($($hostVersion.Name), $architecture)." }
        }
        $destination = Join-PathParts $hostsRoot @("net48", $architecture)
        & dotnet publish $hostProject -f net48 -c $Configuration -p:PlatformTarget=$architecture -o $destination
        if ($LASTEXITCODE -ne 0) { throw "TwainAux host publish failed (net48, $architecture)." }
    }

    $cliHosts = Join-PathParts $cliOut @("hosts", "twain-aux")
    Remove-Item $cliHosts -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Path $cliHosts -Force | Out-Null
    Copy-Item (Join-Path $hostsRoot "*") $cliHosts -Recurse -Force
    foreach ($folder in @($appOut, $cliOut)) {
        Get-ChildItem -Path $folder -File -Filter "Saraff.DjVu.Archiver.Scanning.Twain.Host.*" -ErrorAction SilentlyContinue |
            Remove-Item -Force
    }
    foreach ($architecture in @("x64", "x86")) {
        $hostExe = Join-PathParts $hostsRoot @("net10", $architecture, "Saraff.DjVu.Archiver.Scanning.Twain.Host.exe")
        if (-not (Test-Path $hostExe)) {
            throw "TwainAux host missing after publish: $hostExe"
        }
    }
}

$tessdata = Join-Path $appOut "tessdata"
if (-not (Test-Path (Join-Path $tessdata "rus.traineddata")) -or
    -not (Test-Path (Join-Path $tessdata "eng.traineddata"))) {
    Write-Warning "tessdata (rus/eng) not found in App publish output: $tessdata"
}

$pdfium = Get-ChildItem -Path $appOut -Recurse -File -Filter "*pdfium*" -ErrorAction SilentlyContinue
if (-not $pdfium) {
    Write-Warning "PDFium native library not found in App publish output."
}

Copy-Item (Join-Path $root "README.md") (Join-Path $output "README.md") -Force
if (Test-Path (Join-Path $root "LICENSE")) {
    Copy-Item (Join-Path $root "LICENSE") (Join-Path $output "LICENSE") -Force
}
Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.md") (Join-Path $output "THIRD-PARTY-NOTICES.md") -Force
Copy-Item (Join-PathParts $root @("docs", "SARAFF.DjVuFolio-user-guide.md")) (Join-Path $output "USER-GUIDE.md") -Force

if (-not $isWindowsRuntime) {
    $linuxScripts = Join-PathParts $root @("scripts", "linux")
    Copy-Item (Join-Path $linuxScripts "SARAFF.DjVuFolio.desktop") (Join-Path $output "SARAFF.DjVuFolio.desktop") -Force
    Copy-Item (Join-Path $linuxScripts "install-linux.sh") (Join-Path $output "install-linux.sh") -Force
}

if ($isWindowsRuntime) {
    $archive = Join-PathParts $root @($OutputRoot, "SARAFF.DjVuFolio-$Runtime-$Configuration.zip")
    if (Test-Path $archive) { Remove-Item $archive -Force }
    Compress-Archive -Path (Join-Path $output "*") -DestinationPath $archive -Force
} else {
    $archive = Join-PathParts $root @($OutputRoot, "SARAFF.DjVuFolio-$Runtime-$Configuration.tar.gz")
    if (Test-Path $archive) { Remove-Item $archive -Force }
    & tar -czf $archive -C $output .
    if ($LASTEXITCODE -ne 0) { throw "tar failed." }
}

Write-Host "Output:  $output"
Write-Host "Archive: $archive"
