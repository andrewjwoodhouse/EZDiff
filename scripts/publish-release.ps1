# Copyright (c) 2026 Andrew Woodhouse.
# Licensed under the MIT License.
#
# Reproducible release build script for EZDiff:
#   1. Publishes self-contained single-file executable -> publish\EZDiff.exe
#   2. Copies sample files (.docx, .xlsx, .csv, .png, .zip, .txt, .bin) -> publish\Samples\
#   3. Builds standalone Setup installer with matching AppIcon.ico -> publish\EZDiff-Setup-1.0.0-x64.exe
#   (Pass -IncludeMsix if you also want to generate a Windows MSIX package.)

param(
    [string]$Configuration = "Release",
    [string]$Platform = "x64",
    [switch]$NoRestore,
    [switch]$IncludeMsix
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$PublishDir = Join-Path $RepoRoot "publish"
$SetupProjectDir = Join-Path $RepoRoot "Installer\EZDiff.Setup"
$SetupProject = Join-Path $SetupProjectDir "EZDiff.Setup.csproj"
$SetupPayloadZip = Join-Path $SetupProjectDir "payload.zip"
$SetupStageDir = Join-Path $SetupProjectDir "obj\stage_payload"

Write-Host "==> Cleaning publish directory: $PublishDir"
if (Test-Path $PublishDir) {
    Remove-Item -Recurse -Force $PublishDir
}
New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

Write-Host "==> Publishing self-contained single-file executable ($Platform)..."
$sfArgs = @(
    "publish", (Join-Path $RepoRoot "EZDiff.csproj"),
    "-c", $Configuration,
    "-p:Platform=$Platform",
    "-p:PublishProfile=win-x64-singlefile",
    "--disable-build-servers"
)
if ($NoRestore) { $sfArgs += "--no-restore" }
& dotnet @sfArgs
if ($LASTEXITCODE -ne 0) { throw "Single-file publish failed." }

$samplesSrc = Join-Path $RepoRoot "Samples"
$samplesDst = Join-Path $PublishDir "Samples"
if (Test-Path $samplesSrc) {
    New-Item -ItemType Directory -Force -Path $samplesDst | Out-Null
    Copy-Item -Path (Join-Path $samplesSrc "*") -Destination $samplesDst -Recurse -Force
}

Write-Host "==> Packaging Setup installer payload..."
if (Test-Path $SetupStageDir) { Remove-Item -Recurse -Force $SetupStageDir }
if (Test-Path $SetupPayloadZip) { Remove-Item -Force $SetupPayloadZip }
New-Item -ItemType Directory -Force -Path $SetupStageDir | Out-Null
Copy-Item -Path (Join-Path $PublishDir "EZDiff.exe") -Destination $SetupStageDir -Force
Copy-Item -Path (Join-Path $RepoRoot "LICENSE.md") -Destination $SetupStageDir -Force
if (Test-Path $samplesDst) {
    Copy-Item -Path $samplesDst -Destination (Join-Path $SetupStageDir "Samples") -Recurse -Force
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($SetupStageDir, $SetupPayloadZip, [System.IO.Compression.CompressionLevel]::Fastest, $false)

Write-Host "==> Building Windows Setup installer executable (with matching EZDiff icon)..."
$setupArgs = @(
    "publish", $SetupProject,
    "-c", $Configuration,
    "-r", "win-$($Platform.ToLowerInvariant())",
    "-o", $PublishDir,
    "--disable-build-servers"
)
if ($NoRestore) { $setupArgs += "--no-restore" }
& dotnet @setupArgs
if ($LASTEXITCODE -ne 0) { throw "Setup installer publish failed." }

Remove-Item -Force $SetupPayloadZip -ErrorAction SilentlyContinue
Remove-Item -Recurse -Force $SetupStageDir -ErrorAction SilentlyContinue

Write-Host "==> Generating SHA256SUMS.txt..."
$checksumTargets = @(
    (Join-Path $PublishDir "EZDiff.exe"),
    (Join-Path $PublishDir "EZDiff-Setup-1.0.0-x64.exe")
) | Where-Object { Test-Path $_ }
$checksumLines = foreach ($file in $checksumTargets) {
    $hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $file)"
}
$checksumLines | Set-Content -Path (Join-Path $PublishDir "SHA256SUMS.txt") -Encoding ascii

if ($IncludeMsix) {
    $MsixStagingDir = Join-Path $PublishDir "msix"
    Write-Host "==> Building optional Windows MSIX installer package ($Platform)..."
    $msixArgs = @(
        "build", (Join-Path $RepoRoot "EZDiff.csproj"),
        "-c", $Configuration,
        "-p:Platform=$Platform",
        "-p:RuntimeIdentifier=win-$($Platform.ToLowerInvariant())",
        "-p:GenerateAppxPackageOnBuild=true",
        "-p:AppxPackageSigningEnabled=false",
        "-p:UapAppxPackageBuildMode=SideloadOnly",
        "-p:AppxPackageDir=$MsixStagingDir\",
        "-p:PublishTrimmed=false",
        "-p:PublishReadyToRun=false",
        "-p:WindowsAppSDKSelfContained=true",
        "--disable-build-servers"
    )
    if ($NoRestore) { $msixArgs += "--no-restore" }
    & dotnet @msixArgs
    if ($LASTEXITCODE -ne 0) { throw "MSIX packaging failed." }

    $msixFile = Get-ChildItem -Path $MsixStagingDir -Recurse -Filter "*.msix" | Select-Object -First 1
    if ($msixFile) {
        Copy-Item -Path $msixFile.FullName -Destination (Join-Path $PublishDir $msixFile.Name) -Force
    }
}

Write-Host "==> Published artifacts ready in: $PublishDir"
Get-ChildItem -Path $PublishDir | Format-Table Name, Length -AutoSize
