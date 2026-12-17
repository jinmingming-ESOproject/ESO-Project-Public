param(
    [ValidateSet('Signed', 'None')]
    [string]$Mode = 'Signed',
    [string]$SysPath = '',
    [string]$CatPath = '',
    [string]$CerPath = '',
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw 'This script must run elevated (Administrator).'
}

if ($Mode -eq 'None') {
    Write-Host '==> 选择原版系统磁盘栈：不安装 ESO 内核驱动'
    & sc.exe stop EsoDisk 2>$null | Out-Null
    & sc.exe delete EsoDisk 2>$null | Out-Null
    Write-Host 'ESO driver is not installed; the application will run in limited mode.'
    exit 0
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($SysPath)) { $SysPath = Join-Path $root 'out\x64\Release\EsoDisk.sys' }
if ([string]::IsNullOrWhiteSpace($CatPath)) { $CatPath = Join-Path $root 'out\x64\Release\EsoDisk.cat' }
if ([string]::IsNullOrWhiteSpace($CerPath)) { $CerPath = Join-Path $root '..\.tmp\driver-signing\eso-test-driver.cer' }

foreach ($path in @($SysPath, $CatPath, $CerPath)) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Missing required file: $path" }
}

Write-Host '==> Import test certificate into LocalMachine Root and TrustedPublisher'
Import-Certificate -FilePath $CerPath -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
Import-Certificate -FilePath $CerPath -CertStoreLocation 'Cert:\LocalMachine\TrustedPublisher' | Out-Null

Write-Host '==> Remove any previous EsoDisk service'
& sc.exe stop EsoDisk 2>$null | Out-Null
& sc.exe delete EsoDisk 2>$null | Out-Null
Start-Sleep -Seconds 1

Write-Host '==> Stage driver into System32\drivers (boot-start requires a boot-visible path)'
$targetSys = Join-Path $env:SystemRoot 'System32\drivers\EsoDisk.sys'
Copy-Item -LiteralPath $SysPath -Destination $targetSys -Force

Write-Host '==> Create boot-start kernel service'
& sc.exe create EsoDisk type= kernel start= boot error= normal binPath= '\SystemRoot\System32\drivers\EsoDisk.sys' DisplayName= 'ESO Disk Filter Driver'
if ($LASTEXITCODE -ne 0) { throw "sc create failed with exit code $LASTEXITCODE." }

Write-Host '==> Service configuration'
& sc.exe qc EsoDisk

if (-not $NoStart) {
    Write-Host '==> Start driver'
    & sc.exe start EsoDisk
    $startExit = $LASTEXITCODE
    Write-Host "sc start exit=$startExit"
    & sc.exe query EsoDisk
}

Write-Host '==> Driver file'
Get-Item -LiteralPath $targetSys | Select-Object FullName, Length, LastWriteTime
Get-FileHash -LiteralPath $targetSys -Algorithm SHA256 | Select-Object Hash
