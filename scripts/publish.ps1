#requires -Version 5.1
<#
.SYNOPSIS
    Builds, optionally signs and packages the single-file Cyrix executable.

.DESCRIPTION
    Produces dist/Cyrix.exe as a self-contained single file, signs it with
    Authenticode when a certificate is supplied, verifies the signature, writes
    SHA256SUMS.txt and optionally creates a distribution zip.

    Signing credentials can be passed as parameters or through the
    CYRIX_SIGN_CERT and CYRIX_SIGN_PASSWORD environment variables. Without
    them the build is produced unsigned with a warning.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/publish.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 `
        -CertificatePath C:\keys\cyrix.pfx -Zip
#>
[CmdletBinding()]
param(
    [string]$Output = 'dist',
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [string]$CertificatePath,
    [string]$CertificatePassword,
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    [switch]$SkipSign,
    [switch]$Zip
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/Cyrix/Cyrix.csproj'
$outputPath = if ([IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $root $Output }

Set-Location $root

$projectXml = [xml](Get-Content -Raw $project)
$version = @($projectXml.Project.PropertyGroup.Version) | Where-Object { $_ } | Select-Object -First 1

if (-not $version) {
    throw 'The version could not be read from src/Cyrix/Cyrix.csproj.'
}

if ($env:GITHUB_REF_NAME -like 'v*' -and $env:GITHUB_REF_NAME.Substring(1) -ne $version) {
    Write-Warning "Tag $env:GITHUB_REF_NAME does not match project version $version."
}

Write-Host ''
Write-Host "Cyrix $version ($Runtime)" -ForegroundColor Cyan
Write-Host ''

if (Test-Path $outputPath) {
    Remove-Item $outputPath -Recurse -Force
}

New-Item -ItemType Directory -Path $outputPath -Force | Out-Null

Write-Host 'Publishing single-file executable...'
& dotnet publish $project `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:EnableWindowsTargeting=true `
    -o $outputPath

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$exe = Join-Path $outputPath 'Cyrix.exe'

if (-not (Test-Path $exe)) {
    throw "Publish did not produce $exe."
}

if (-not $SkipSign) {
    if (-not $CertificatePath) { $CertificatePath = $env:CYRIX_SIGN_CERT }
    if (-not $CertificatePassword) { $CertificatePassword = $env:CYRIX_SIGN_PASSWORD }

    if ($CertificatePath) {
        if (-not (Test-Path $CertificatePath)) {
            throw "Signing certificate not found: $CertificatePath"
        }

        $signtoolCommand = Get-Command signtool.exe -ErrorAction SilentlyContinue
        $signtoolPath = if ($signtoolCommand) { $signtoolCommand.Source } else { $null }

        if (-not $signtoolPath) {
            $kitsRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'

            if (Test-Path $kitsRoot) {
                $signtoolPath = Get-ChildItem $kitsRoot -Directory |
                    Sort-Object Name -Descending |
                    ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
                    Where-Object { Test-Path $_ } |
                    Select-Object -First 1
            }
        }

        if (-not $signtoolPath) {
            throw 'signtool.exe was not found. Install the Windows SDK or run with -SkipSign.'
        }

        Write-Host "Signing with $signtoolPath..."

        & $signtoolPath sign /fd SHA256 /f $CertificatePath /p $CertificatePassword /tr $TimestampUrl /td SHA256 $exe

        if ($LASTEXITCODE -ne 0) {
            throw "signtool failed with exit code $LASTEXITCODE."
        }
    }
    else {
        Write-Warning 'No signing certificate supplied. The build will be unsigned.'
        Write-Host 'Pass -CertificatePath <pfx> -CertificatePassword <password>, set CYRIX_SIGN_CERT and CYRIX_SIGN_PASSWORD,'
        Write-Host 'or use -SkipSign to make the intent explicit.'
    }
}

$signature = Get-AuthenticodeSignature $exe
$signatureText = if ($signature.SignerCertificate) {
    "$($signature.Status) - $($signature.SignerCertificate.Subject)"
}
else {
    "$($signature.Status) - unsigned"
}

Write-Host ''
Write-Host "Authenticode: $signatureText"

$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$sumsFile = Join-Path $outputPath 'SHA256SUMS.txt'
[IO.File]::WriteAllText($sumsFile, "$hash  Cyrix.exe`n", [Text.Encoding]::ASCII)

$zipFile = $null

if ($Zip) {
    $zipFile = Join-Path $outputPath "Cyrix-$version-$Runtime.zip"

    Write-Host "Creating $zipFile..."
    Compress-Archive -Path $exe, $sumsFile, (Join-Path $root 'README.md') -DestinationPath $zipFile -Force
}

$size = [Math]::Round((Get-Item $exe).Length / 1MB, 1)

Write-Host ''
Write-Host "Ready: $exe ($size MB)" -ForegroundColor Green
Write-Host "SHA-256: $hash"
Write-Host "Checksums: $sumsFile"

if ($zipFile) {
    Write-Host "Package: $zipFile"
}
