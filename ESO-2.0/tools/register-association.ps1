param(
    [string]$ExePath = "",
    [string]$IconPath = "",
    [switch]$Unregister
)

# Registers (or removes) the per-user ESO file associations.
# Each extension has its own ProgID so .eso, .eso2, .eso3 and .esox can show
# different icons while still launching the same Eso.Studio.exe.
$ErrorActionPreference = "Continue"
$reg = Join-Path $env:SystemRoot "System32\reg.exe"
$root = "HKCU\Software\Classes"
$regRoot = "HKEY_CURRENT_USER\Software\Classes"

$associations = @(
    @{ Ext = ".eso";  Prog = "ESO.Eso";  Icon = "eso-file.ico";  Label = "ESO Container" },
    @{ Ext = ".eso2"; Prog = "ESO.Eso2"; Icon = "eso2-file.ico"; Label = "ESO2 Disk Container" },
    @{ Ext = ".eso3"; Prog = "ESO.Eso3"; Icon = "eso3-file.ico"; Label = "ESO3 Disk Container" },
    @{ Ext = ".esox"; Prog = "ESO.Esox"; Icon = "esox-file.ico"; Label = "ESOX Disk Container" },
    @{ Ext = ".esokey"; Prog = "ESO.Esokey"; Icon = "esokey.ico"; Label = "ESO Encrypted Key File" }
)

function ConvertTo-RegLiteral {
    param([string]$Text)
    return $Text.Replace("\", "\\").Replace('"', '\"')
}

function Get-RegDefault {
    param([string]$Key)
    if (-not (Test-Path -LiteralPath "Registry::$Key")) { return $null }
    return (Get-Item -LiteralPath "Registry::$Key").GetValue("")
}

function Assert-RegDefault {
    param([string]$Key, [string]$Expected)
    $actual = Get-RegDefault $Key
    if ($actual -ne $Expected) {
        throw "registry verification failed: $Key default is '$actual', expected '$Expected'"
    }
}

if ($Unregister) {
    foreach ($item in $associations) {
        & $reg delete "$root\$($item.Prog)" /f *> $null
        $extKey = "$root\$($item.Ext)"
        if ((Get-RegDefault $extKey) -eq $item.Prog) {
            & $reg delete $extKey /ve /f *> $null
        }
        & $reg delete "$extKey\OpenWithProgids" /v $item.Prog /f *> $null
    }
    # Remove the legacy shared ProgID as well.
    & $reg delete "$root\ESO.Container" /f *> $null
    exit 0
}

if (-not $ExePath -or -not (Test-Path -LiteralPath $ExePath)) {
    throw "Eso.Studio.exe not found."
}

$exeResolved = (Resolve-Path -LiteralPath $ExePath).Path
$brandingDir = Join-Path (Split-Path -Parent $exeResolved) "branding"
if (-not (Test-Path -LiteralPath $brandingDir)) {
    $brandingDir = Split-Path -Parent $IconPath
}

$iconPaths = @{}
foreach ($item in $associations) {
    $candidate = Join-Path $brandingDir $item.Icon
    if ($item.Ext -eq ".eso" -and $IconPath -and (Test-Path -LiteralPath $IconPath)) {
        $candidate = (Resolve-Path -LiteralPath $IconPath).Path
    }
    elseif (-not (Test-Path -LiteralPath $candidate) -and $IconPath -and (Test-Path -LiteralPath $IconPath)) {
        $candidate = (Resolve-Path -LiteralPath $IconPath).Path
    }
    if (-not (Test-Path -LiteralPath $candidate)) {
        throw "File icon not found for $($item.Ext): $candidate"
    }
    $iconPaths[$item.Ext] = (Resolve-Path -LiteralPath $candidate).Path
}

$exeReg = ConvertTo-RegLiteral $exeResolved
$commandReg = '@="\"' + $exeReg + '\" \"%1\""'
$lines = @('Windows Registry Editor Version 5.00', '')
foreach ($item in $associations) {
    $extKey = "$regRoot\$($item.Ext)"
    $progKey = "$regRoot\$($item.Prog)"
    $icoReg = ConvertTo-RegLiteral $iconPaths[$item.Ext]

    $lines += @(
        "[$extKey]",
        ('@="{0}"' -f $item.Prog),
        '',
        "[$extKey\OpenWithProgids]",
        ('"{0}"=""' -f $item.Prog),
        '',
        "[$progKey]",
        ('@="{0}"' -f $item.Label),
        '',
        "[$progKey\DefaultIcon]",
        ('@="' + $icoReg + '"'),
        '',
        "[$progKey\shell\open]",
        '"FriendlyAppName"="ESO Studio"',
        '',
        "[$progKey\shell\open\command]",
        $commandReg,
        ''
    )
}

$regFile = Join-Path $env:TEMP "eso-association.reg"
[System.IO.File]::WriteAllLines($regFile, $lines, (New-Object System.Text.UnicodeEncoding($false, $true)))
& $reg import $regFile *> $null
if ($LASTEXITCODE -ne 0) {
    throw "reg.exe import failed (exit $LASTEXITCODE): $regFile"
}
Remove-Item -LiteralPath $regFile -Force -ErrorAction SilentlyContinue

foreach ($item in $associations) {
    Assert-RegDefault "$root\$($item.Ext)" $item.Prog
    Assert-RegDefault "$root\$($item.Prog)" $item.Label
    Assert-RegDefault "$root\$($item.Prog)\DefaultIcon" $iconPaths[$item.Ext]
    Assert-RegDefault "$root\$($item.Prog)\shell\open\command" ('"{0}" "%1"' -f $exeResolved)
}

try {
    Add-Type -Namespace Eso -Name ShellNotify -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("shell32.dll")]
public static extern void SHChangeNotify(int eventId, int flags, System.IntPtr item1, System.IntPtr item2);
'@
    [Eso.ShellNotify]::SHChangeNotify(0x08000000, 0x0000, [System.IntPtr]::Zero, [System.IntPtr]::Zero)
} catch {
}

exit 0
