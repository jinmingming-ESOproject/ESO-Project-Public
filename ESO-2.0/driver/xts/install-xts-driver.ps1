param(
    [string]$LogPath = "",
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$appRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ([string]::IsNullOrWhiteSpace($LogPath)) {
    $LogPath = Join-Path $appRoot 'logs\EsoStudioDriverInstall.log'
}
$logDir = Split-Path -Parent $LogPath
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

function Write-Log([string]$Text) {
    $line = '[{0}] {1}' -f (Get-Date -Format 'HH:mm:ss'), $Text
    Write-Host $line
    Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
}

function Fail([string]$Text) {
    Write-Log ('ERROR: ' + $Text)
    exit 1
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Fail '必须以管理员身份运行；GUI 应通过 UAC 启动本脚本。'
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$unsignedDir = Join-Path $root 'unsigned'
$unsignedSys = Join-Path $unsignedDir 'EsoXtsDisk.sys'
$unsignedInf = Join-Path $unsignedDir 'EsoXtsDisk.inf'
$targetSys = Join-Path $env:SystemRoot 'System32\drivers\EsoXtsDisk.sys'
$sc = Join-Path $env:SystemRoot 'System32\sc.exe'
$bcdedit = Join-Path $env:SystemRoot 'System32\bcdedit.exe'
$serviceName = 'EsoXtsDisk'
$subject = 'CN=ESO Studio Local Driver'

Write-Log '== ESO Studio 本机自签驱动安装 =='
Write-Log ('package=' + $root)
Write-Log ('log=' + $LogPath)

if (-not (Test-Path -LiteralPath $unsignedSys)) {
    Fail ('安装包缺少未签名驱动：' + $unsignedSys)
}
if (-not (Test-Path -LiteralPath $unsignedInf)) {
    Fail ('安装包缺少 INF：' + $unsignedInf)
}

$sourceSignature = Get-AuthenticodeSignature -LiteralPath $unsignedSys
if ($sourceSignature.Status -ne 'NotSigned') {
    Fail ('安装包里的 EsoXtsDisk.sys 不是未签名版本，当前状态：' + $sourceSignature.Status +
        '。请使用只包含 unsigned 目录的发布包。')
}
Write-Log 'source sys = NotSigned（符合预期）'

# 1. 检查启动配置。GUI 会先做同样的检查；脚本再拒绝一次，避免被绕过。
if (-not (Test-Path -LiteralPath $bcdedit)) {
    Fail ('找不到 bcdedit：' + $bcdedit)
}
$bcd = & $bcdedit /enum '{current}' 2>&1 | Out-String
if ($bcd -notmatch '(?im)^\s*testsigning\s+Yes\b') {
    Fail ('测试签名未启用（testsigning=off）。未开启测试模式时加载本机自签驱动会失败，' +
        '可能蓝屏或出现 0xC0000428。请先开启测试签名并重启，再运行本脚本。')
}

# 1b. 只检查 bcdedit 配置还不够：设置 testsigning 后没有重启时，配置是 Yes，
# 但当前内核仍然不是测试签名模式。这里读取 CodeIntegrityOptions 的实际状态。
$ciCode = @'
using System;
using System.Runtime.InteropServices;
public static class EsoStudioCodeIntegrity
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Info { public int Length; public int Options; }
    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returned);
    public static int ReadOptions()
    {
        var i = new Info { Length = Marshal.SizeOf(typeof(Info)) };
        IntPtr p = Marshal.AllocHGlobal(i.Length);
        try
        {
            Marshal.StructureToPtr(i, p, false);
            int returned;
            int status = NtQuerySystemInformation(103, p, i.Length, out returned);
            if (status != 0) return -1;
            var r = (Info)Marshal.PtrToStructure(p, typeof(Info));
            return r.Options;
        }
        finally { Marshal.FreeHGlobal(p); }
    }
}
'@
try {
    Add-Type -TypeDefinition $ciCode -ErrorAction Stop
    $ciOptions = [EsoStudioCodeIntegrity]::ReadOptions()
} catch {
    Fail ('无法读取当前启动的代码完整性状态：' + $_.Exception.Message)
}
if ($ciOptions -lt 0) {
    Fail '无法读取当前启动的代码完整性状态（NtQuerySystemInformation 失败）。'
}
if (($ciOptions -band 2) -eq 0) {
    Fail ('testsigning 已写入配置，但当前这次启动还没有生效。必须重启后再运行本脚本；' +
        '现在安装/加载仍可能蓝屏或出现 0xC0000428。')
}
Write-Log ('当前启动测试签名已生效（CodeIntegrityOptions=0x{0:X}）' -f $ciOptions)

$secureBoot = $false
try {
    $sb = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\State' -ErrorAction Stop
    $secureBoot = ($sb.UEFISecureBootEnabled -ne 0)
} catch {
}
if ($secureBoot) {
    Fail 'Secure Boot 已开启。Secure Boot 开启时不接受本机自签驱动；请先在 UEFI 关闭 Secure Boot，或改用正式签名驱动。'
}
Write-Log 'testsigning=Yes；Secure Boot=关闭或未启用'

# 2. 在本机生成或复用一张不可导出的代码签名证书。
$storePath = 'Cert:\LocalMachine\My'
$cert = Get-ChildItem -LiteralPath $storePath -ErrorAction SilentlyContinue |
    Where-Object {
        $_.Subject -eq $subject -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date).AddDays(30)
    } |
    Sort-Object NotAfter -Descending |
    Select-Object -First 1

if ($null -eq $cert) {
    Write-Log ('生成自签证书：' + $subject)
    $cert = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject $subject `
        -CertStoreLocation $storePath `
        -KeyExportPolicy NonExportable `
        -KeyUsage DigitalSignature `
        -KeyLength 2048 `
        -HashAlgorithm SHA256 `
        -NotAfter (Get-Date).AddYears(5) `
        -FriendlyName 'ESO Studio local driver signing'
} else {
    Write-Log ('复用本机证书：' + $cert.Thumbprint)
}
if ($null -eq $cert -or -not $cert.HasPrivateKey) {
    Fail '本机证书创建/读取失败：没有可用的私钥。'
}
Write-Log ('certificate=' + $cert.Thumbprint)

$tempDir = Join-Path $appRoot 'runtime\driver-sign'
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null
$publicCer = Join-Path $tempDir 'eso-studio-local-driver.cer'
$tempSys = Join-Path $tempDir 'EsoXtsDisk.sys'
Export-Certificate -Cert $cert -FilePath $publicCer | Out-Null

# 3. 只把公钥证书加入本机信任链；私钥始终留在 LocalMachine\My。
foreach ($storeName in @('Root', 'TrustedPublisher')) {
    $store = 'Cert:\LocalMachine\' + $storeName
    $existing = Get-ChildItem -LiteralPath $store -ErrorAction SilentlyContinue |
        Where-Object { $_.Thumbprint -eq $cert.Thumbprint } |
        Select-Object -First 1
    if ($null -eq $existing) {
        Import-Certificate -FilePath $publicCer -CertStoreLocation $store | Out-Null
        Write-Log ('imported public cert -> ' + $store)
    }
}

# 4. 在临时目录中对未签名文件做 Authenticode 嵌入式签名；安装包本体保持未签名。
Copy-Item -LiteralPath $unsignedSys -Destination $tempSys -Force
Write-Log '对未签名 sys 做嵌入式 Authenticode 签名'
$signResult = Set-AuthenticodeSignature -FilePath $tempSys -Certificate $cert -HashAlgorithm SHA256
Write-Log ('sign status=' + $signResult.Status + '; ' + $signResult.StatusMessage)
if ($signResult.Status -ne 'Valid') {
    Fail ('嵌入式签名验证失败：' + $signResult.Status + ' ' + $signResult.StatusMessage +
        '。请确认证书已加入 LocalMachine\Root 和 TrustedPublisher。')
}

# 5. 停止旧服务/清理旧服务。标记删除的服务必须重启后再装。
$alreadyInstalled = $false
$newHash = (Get-FileHash -LiteralPath $tempSys -Algorithm SHA256).Hash
$regPath = 'HKLM:\SYSTEM\CurrentControlSet\Services\' + $serviceName
if (Test-Path -LiteralPath $regPath) {
    $svc = Get-ItemProperty -LiteralPath $regPath -ErrorAction SilentlyContinue
    if ($null -ne $svc -and $null -ne $svc.DeleteFlag -and [int]$svc.DeleteFlag -ne 0) {
        Fail '服务已标记删除（DeleteFlag=1）。请重启系统让旧服务消失，再重新运行安装。'
    }

    $query = & $sc query $serviceName 2>&1 | Out-String
    if ($query -match 'STATE\s+:\s+4\s+RUNNING') {
        $installedSig = if (Test-Path -LiteralPath $targetSys) {
            Get-AuthenticodeSignature -LiteralPath $targetSys
        } else { $null }
        $installedHash = if (Test-Path -LiteralPath $targetSys) {
            (Get-FileHash -LiteralPath $targetSys -Algorithm SHA256).Hash
        } else { '' }
        if ($installedHash -eq $newHash -and $null -ne $installedSig -and $installedSig.Status -eq 'Valid') {
            Write-Log '已安装驱动与本次签名文件哈希一致，跳过替换，保留运行中的服务'
            $alreadyInstalled = $true
        } else {
            Write-Log '旧服务仍在运行，尝试停止'
            & $sc stop $serviceName | Out-Host
            if ($LASTEXITCODE -ne 0) {
                Fail ('旧服务停止失败，退出码 ' + $LASTEXITCODE +
                    '（1052 表示驱动未提供停止控制）。当前驱动已在使用，不能热替换；' +
                    '请重启系统后再运行安装，安装会自动清理未运行的服务。')
            }

            $stopped = $false
            for ($i = 0; $i -lt 20; $i++) {
                Start-Sleep -Seconds 1
                $stateNow = & $sc query $serviceName 2>&1 | Out-String
                if ($stateNow -notmatch 'STATE\s+:\s+4\s+RUNNING') {
                    $stopped = $true
                    break
                }
            }
            if (-not $stopped) {
                Fail '旧服务在 20 秒内没有停止；可能仍有挂载盘/Studio 窗口/IOCTL 占用。请重启后再安装。'
            }
        }
    }
    if (-not $alreadyInstalled) {
        Write-Log '删除旧服务（如果存在）'
        & $sc delete $serviceName | Out-Host
        Start-Sleep -Seconds 2
        if (Test-Path -LiteralPath $regPath) {
            $svcAfterDelete = Get-ItemProperty -LiteralPath $regPath -ErrorAction SilentlyContinue
            if ($null -ne $svcAfterDelete -and $null -ne $svcAfterDelete.DeleteFlag -and [int]$svcAfterDelete.DeleteFlag -ne 0) {
                Fail '旧服务已标记删除但仍未消失；请重启系统后再安装。'
            }
        }
    }
}

if (-not $alreadyInstalled) {
    Write-Log ('复制已签名驱动到 ' + $targetSys)
    Copy-Item -LiteralPath $tempSys -Destination $targetSys -Force
    Get-Item -LiteralPath $targetSys | Select-Object FullName, Length, LastWriteTime | Out-Host

    Write-Log '创建 DEMAND_START 内核服务'
    & $sc create $serviceName type= kernel start= demand error= normal `
        binPath= '\SystemRoot\System32\drivers\EsoXtsDisk.sys' `
        DisplayName= 'ESO XTS Disk Prototype' | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Fail ('sc create 失败，退出码 ' + $LASTEXITCODE + '。')
    }
}

if ($alreadyInstalled) {
    Write-Log '驱动已安装并在运行，跳过启动'
} elseif (-not $NoStart) {
    Write-Log '启动驱动'
    & $sc start $serviceName | Out-Host
    if ($LASTEXITCODE -ne 0) {
        $hint = '驱动启动失败。'
        if ($LASTEXITCODE -in 577, 1275) {
            $hint += ' 常见原因是测试签名未生效、证书未受信任或 Secure Boot 仍开启；先重启并确认测试模式，' +
                '不要反复直接加载，否则可能蓝屏或 0xC0000428。'
        }
        Fail ($hint + ' 退出码 ' + $LASTEXITCODE + '。')
    }
    & $sc query $serviceName | Out-Host

    $state = (& $sc query $serviceName 2>&1 | Out-String)
    if ($state -notmatch 'STATE\s+:\s+4\s+RUNNING') {
        Fail '驱动启动后没有进入 RUNNING 状态；请查看 sc query 输出和系统事件日志。'
    }
}

$signature = Get-AuthenticodeSignature -LiteralPath $targetSys
$result = [ordered]@{
    ok = $true
    certificateSubject = [string]$cert.Subject
    certificateThumbprint = [string]$cert.Thumbprint
    driverPath = $targetSys
    driverSha256 = (Get-FileHash -LiteralPath $targetSys -Algorithm SHA256).Hash
    signatureStatus = [string]$signature.Status
    started = (-not $NoStart)
    alreadyInstalled = $alreadyInstalled
}
Write-Log ('RESULT ' + ($result | ConvertTo-Json -Compress))

Remove-Item -LiteralPath $tempSys -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $publicCer -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
Write-Log '== 安装完成 =='
exit 0
