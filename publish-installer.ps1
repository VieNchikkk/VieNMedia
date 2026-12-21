#Requires -Version 5.1
<#
.SYNOPSIS
    Собирает VieNMedia.exe и установщик release\VieNMedia-<версия>-setup.exe.

.DESCRIPTION
    1) Компилирует VieNMedia.exe встроенным компилятором .NET Framework (csc.exe, как build.cmd).
    2) Компилирует installer.iss через Inno Setup 6 (ISCC.exe).
    3) Подписывает exe и установщик сертификатом из CurrentUser\My (по умолчанию CN=VieN).
    4) Пишет release\SHA256SUMS.txt.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File publish-installer.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File publish-installer.ps1 -NoSign
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [string]$IsccPath,
    [switch]$NoSign,
    [string]$Thumbprint,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location -LiteralPath $root

# ---------- 1. exe ----------
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $csc)) {
    throw 'Не найден csc.exe (.NET Framework 4.x). Соберите проект в Visual Studio или установите .NET Framework.'
}

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\WPF'
$fwr = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath (Join-Path $fwr 'System.Windows.Forms.dll'))) {
    $fwr = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
if (-not (Test-Path -LiteralPath (Join-Path $fw 'PresentationCore.dll'))) {
    $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\WPF'
}

$exePath = Join-Path $root 'VieNMedia.exe'
$cscArgs = @(
    '/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001'
)
if (Test-Path -LiteralPath (Join-Path $root 'app.ico')) { $cscArgs += '/win32icon:app.ico' }
$cscArgs += @(
    '/win32manifest:app.manifest',
    "/out:$exePath",
    "/r:`"$(Join-Path $fw 'PresentationFramework.dll')`"",
    "/r:`"$(Join-Path $fw 'PresentationCore.dll')`"",
    "/r:`"$(Join-Path $fw 'WindowsBase.dll')`"",
    "/r:`"$(Join-Path $fwr 'System.Windows.Forms.dll')`"",
    "/r:`"$(Join-Path $fwr 'System.Xaml.dll')`"",
    "/r:`"$(Join-Path $fwr 'System.dll')`"",
    "/r:`"$(Join-Path $fwr 'System.Core.dll')`"",
    'MediaViewer.cs', 'Theme.cs', 'Properties\AssemblyInfo.cs'
)

Write-Host "Сборка VieNMedia.exe..." -ForegroundColor Cyan
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "csc.exe завершился с кодом $LASTEXITCODE." }

# ---------- 2. Установщик ----------
if (-not $IsccPath) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    )
    $IsccPath = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}
if (-not $IsccPath) {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($command) { $IsccPath = $command.Source }
}
if (-not $IsccPath -or -not (Test-Path -LiteralPath $IsccPath)) {
    throw 'Не найден ISCC.exe (Inno Setup 6). Установите: winget install JRSoftware.InnoSetup'
}

$iss = Join-Path $root 'installer.iss'
$setupPath = Join-Path $root "release\VieNMedia-$Version-setup.exe"

Write-Host "Сборка установщика VieNMedia $Version..." -ForegroundColor Cyan
& $IsccPath "/DAppVersion=$Version" $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC завершился с кодом $LASTEXITCODE." }
if (-not (Test-Path -LiteralPath $setupPath)) { throw "Не найден $setupPath после сборки." }

# ---------- 3. Подпись ----------
if (-not $NoSign) {
    $certificate = $null
    if ($Thumbprint) {
        $certificate = Get-ChildItem Cert:\CurrentUser\My |
            Where-Object { $_.Thumbprint -eq ($Thumbprint -replace '\s', '') } |
            Select-Object -First 1
    }
    else {
        $certificate = Get-ChildItem Cert:\CurrentUser\My |
            Where-Object { $_.Subject -eq 'CN=VieN, O=VieN, C=RU' -and $_.HasPrivateKey } |
            Sort-Object NotAfter -Descending | Select-Object -First 1
    }

    if ($certificate) {
        foreach ($file in @($exePath, $setupPath)) {
            Write-Host "Подпись: $file ($($certificate.Subject))" -ForegroundColor Cyan
            $signature = Set-AuthenticodeSignature -FilePath $file -Certificate $certificate `
                -TimestampServer $TimestampUrl -HashAlgorithm SHA256
            if ($signature.Status -ne 'Valid') {
                Write-Warning "Статус подписи $(Split-Path -Leaf $file): $($signature.Status) — $($signature.StatusMessage)"
            }
        }
    }
    else {
        Write-Host 'Сертификат CN=VieN не найден: сборка без цифровой подписи.' -ForegroundColor Yellow
    }
}

# ---------- 4. Контрольные суммы ----------
$lines = @()
foreach ($file in @($setupPath, $exePath)) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    $lines += "$hash  $(Split-Path -Leaf $file)"
}
$sumsPath = Join-Path $root 'release\SHA256SUMS.txt'
Set-Content -LiteralPath $sumsPath -Value $lines -Encoding ASCII

$setupSize = [math]::Round((Get-Item -LiteralPath $setupPath).Length / 1MB, 1)
Write-Host ''
Write-Host "Готово: $setupPath ($setupSize МБ)" -ForegroundColor Green
Write-Host "Суммы:  $sumsPath"
