param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$MsBuildPath = '',
    [string]$Inf2CatPath = '',
    [string]$SignToolPath = '',
    [switch]$Sign,
    [string]$PfxPath = '',
    [string]$PfxPasswordFile = '',
    [string]$KitVersion = '10.0.26100.0'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'EsoXtsStorM1\EsoXtsStorM1.vcxproj'
$outDir = Join-Path $root "out\x64\$Configuration"
$logPath = Join-Path $root "out\build-m1-$Configuration.log"
$driverVer = '12/04/2026,0.2.3.13'

function Resolve-VsMsBuild {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $installPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath 2>$null | Select-Object -First 1
        if ($installPath) {
            $candidate = Join-Path $installPath.Trim() 'MSBuild\Current\Bin\MSBuild.exe'
            if (Test-Path -LiteralPath $candidate) { return $candidate }
        }
    }
    return $null
}

function Resolve-KitTool {
    param([string]$RelativePath)

    $roots = New-Object System.Collections.Generic.List[string]
    if ($env:WindowsSdkDir) { $roots.Add($env:WindowsSdkDir) }
    foreach ($regPath in @(
        'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots'
    )) {
        if (Test-Path -LiteralPath $regPath) {
            $kitRoot = (Get-ItemProperty -LiteralPath $regPath -Name 'KitsRoot10' -ErrorAction SilentlyContinue).KitsRoot10
            if ($kitRoot) { $roots.Add($kitRoot) }
        }
    }
    foreach ($kitRoot in $roots) {
        $candidate = Join-Path $kitRoot $RelativePath
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    return $null
}

if (-not $MsBuildPath) { $MsBuildPath = Resolve-VsMsBuild }
if (-not $MsBuildPath) { throw 'MSBuild.exe not found. Install Visual Studio 2022 with MSBuild, or pass -MsBuildPath.' }

if (-not $Inf2CatPath) { $Inf2CatPath = Resolve-KitTool "bin\$KitVersion\x86\inf2cat.exe" }
if (-not $Inf2CatPath) { throw "inf2cat.exe for WDK $KitVersion not found. Pass -Inf2CatPath." }

if ($Sign -and -not $SignToolPath) { $SignToolPath = Resolve-KitTool "bin\$KitVersion\x64\signtool.exe" }
if ($Sign -and -not $SignToolPath) { throw "signtool.exe for WDK $KitVersion not found. Pass -SignToolPath." }

if ($Sign) {
    if (-not $PfxPath) { throw 'Pass -PfxPath when -Sign is set.' }
    if (-not $PfxPasswordFile) { throw 'Pass -PfxPasswordFile when -Sign is set.' }
    if (-not (Test-Path -LiteralPath $PfxPath)) { throw "Missing PFX file: $PfxPath" }
    if (-not (Test-Path -LiteralPath $PfxPasswordFile)) { throw "Missing PFX password file: $PfxPasswordFile" }
}

if (Test-Path -LiteralPath $outDir) {
    Remove-Item -LiteralPath $outDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

Write-Host "==> Build $Configuration x64"
& $MsBuildPath $project /m /nologo /v:minimal `
    /p:Configuration=$Configuration `
    /p:Platform=x64 `
    /p:WindowsTargetPlatformVersion=$KitVersion `
    /p:SignMode=Off 2>&1 | Tee-Object -FilePath $logPath
if ($LASTEXITCODE -ne 0) { throw "MSBuild failed with exit code $LASTEXITCODE." }

$sysPath = Join-Path $outDir 'EsoXtsStorM1.sys'
if (-not (Test-Path -LiteralPath $sysPath)) { throw 'EsoXtsStorM1.sys not produced.' }

Copy-Item -LiteralPath (Join-Path $root 'EsoXtsStorM1\EsoXtsStorM1.inf') -Destination $outDir -Force
$infPath = Join-Path $outDir 'EsoXtsStorM1.inf'
$text = [IO.File]::ReadAllText($infPath)
$text = [regex]::Replace($text, '(?m)^DriverVer\s*=.*$', "DriverVer=$driverVer")
[IO.File]::WriteAllText($infPath, $text, (New-Object Text.UTF8Encoding $false))

$cert = $null
$thumbprint = $null
if ($Sign) {
    $password = [IO.File]::ReadAllText($PfxPasswordFile)
    $secure = ConvertTo-SecureString $password -AsPlainText -Force
    $cert = Import-PfxCertificate -FilePath $PfxPath -CertStoreLocation 'Cert:\CurrentUser\My' -Password $secure -Exportable
    $thumbprint = $cert.Thumbprint
    Write-Host "certificate=$thumbprint"

    Write-Host '==> Sign driver image'
    & $SignToolPath sign /fd SHA256 /ph /sha1 $thumbprint /s My $sysPath 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'signtool sign sys failed.' }
}

Write-Host '==> Catalog'
$nestedInfDir = Join-Path $outDir 'esoxtsstorm1'
if (Test-Path -LiteralPath $nestedInfDir) {
    Remove-Item -LiteralPath $nestedInfDir -Recurse -Force
}
& $Inf2CatPath /driver:$outDir /os:10_X64 2>&1 | Tee-Object -FilePath $logPath -Append
if ($LASTEXITCODE -ne 0) { throw "inf2cat failed with exit code $LASTEXITCODE." }
$catPath = Join-Path $outDir 'esoxtsstorm1.cat'
if (-not (Test-Path -LiteralPath $catPath)) { throw 'esoxtsstorm1.cat not produced.' }

if ($Sign) {
    Write-Host '==> Sign catalog'
    & $SignToolPath sign /fd SHA256 /sha1 $thumbprint /s My $catPath 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'signtool sign cat failed.' }

    Write-Host '==> Verify'
    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & $SignToolPath verify /pa /v $sysPath 2>&1 | Tee-Object -FilePath $logPath -Append
    $sysVerifyExit = $LASTEXITCODE
    & $SignToolPath verify /pa /v $catPath 2>&1 | Tee-Object -FilePath $logPath -Append
    $catVerifyExit = $LASTEXITCODE
    $ErrorActionPreference = $previousErrorAction
    if ($sysVerifyExit -ne 0) { Write-Warning 'sys verify failed before certificate trust.' }
    if ($catVerifyExit -ne 0) { Write-Warning 'cat verify failed before certificate trust.' }
}

$infoPath = Join-Path $outDir 'build-info-m1.txt'
$signedText = if ($Sign) { 'true' } else { 'false' }
$lines = @(
    "built_at=$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')",
    "configuration=$Configuration",
    "platform=x64",
    "kit=$KitVersion",
    "driver_ver=$driverVer",
    "signed=$signedText"
)
if ($Sign) {
    $lines += "cert_subject=$($cert.Subject)"
    $lines += "cert_thumbprint=$thumbprint"
}
$lines += @(
    "sys_sha256=$((Get-FileHash -LiteralPath $sysPath -Algorithm SHA256).Hash)",
    "cat_sha256=$((Get-FileHash -LiteralPath $catPath -Algorithm SHA256).Hash)",
    "sys_size=$((Get-Item -LiteralPath $sysPath).Length)",
    "cat_size=$((Get-Item -LiteralPath $catPath).Length)"
)
[IO.File]::WriteAllLines($infoPath, $lines, (New-Object Text.UTF8Encoding $false))
Get-Content -LiteralPath $infoPath

Write-Host "==> Done: $sysPath"
exit 0