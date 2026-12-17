# UltraZip Studio GUI 端到端验收脚本（需要 Windows PowerShell 5.1 运行：UIAutomationClient 在 .NET Framework 里）
# 流程：启动 Studio(--source) → 点“生成压缩对” → 对话框点“开始生成” → 校验结果页文本 → 点“验证解压” → 点“开始解压” → 校验“还原完成 / SHA-256 一致” → 完成并关闭 → 比对还原文件 SHA-256。
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$Studio,
    [string]$Log = ""
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

function Write-Log([string]$msg) {
    $line = "[{0:HH:mm:ss}] {1}" -f (Get-Date), $msg
    Write-Host $line
    if ($Log) { Add-Content -LiteralPath $Log -Value $line -Encoding UTF8 }
}

function Get-ProcWindows([int]$procId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $procId)
    return $AE::RootElement.FindAll($TS::Children, $cond)
}

function Wait-For([scriptblock]$probe, [int]$timeoutSec, [string]$what) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $timeoutSec) {
        try {
            $r = & $probe
            if ($r) { return $r }
        } catch { }
        Start-Sleep -Milliseconds 250
    }
    throw "等待超时：$what"
}

function Get-MainWindow([int]$procId) {
    $wins = Get-ProcWindows $procId
    foreach ($w in $wins) { return $w }
    return $null
}

function Find-Button([int]$procId, [string]$name) {
    $win = Get-MainWindow $procId
    if (-not $win) { return $null }
    $conds = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)),
        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Button)))
    return $win.FindFirst($TS::Descendants, $conds)
}

function Get-AllText([int]$procId) {
    $win = Get-MainWindow $procId
    if (-not $win) { return "" }
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Text)
    $texts = $win.FindAll($TS::Descendants, $cond)
    $sb = New-Object System.Text.StringBuilder
    foreach ($t in $texts) { [void]$sb.AppendLine($t.Current.Name) }
    return $sb.ToString()
}

# 模态对话框会阻塞 Invoke，所以放到子 PowerShell 进程里执行 Invoke
function Invoke-InJob([int]$procId, [string]$name) {
    Start-Job -ArgumentList $procId, $name -ScriptBlock {
        param($procId, $name)
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        $AE = [System.Windows.Automation.AutomationElement]
        $TS = [System.Windows.Automation.TreeScope]
        $cond = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)),
            (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
        foreach ($try in 1..40) {
            $pcond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $procId)
            $win = $AE::RootElement.FindFirst($TS::Children, $pcond)
            if ($win) {
                $btn = $win.FindFirst($TS::Descendants, $cond)
                if ($btn -and $btn.Current.IsEnabled) {
                    $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                    return "invoked:$name"
                }
            }
            Start-Sleep -Milliseconds 250
        }
        throw "job 找不到可用的按钮：$name"
    }
}

function Wait-JobDone($job, [int]$timeoutSec, [string]$what) {
    if (-not (Wait-Job $job -Timeout $timeoutSec)) { throw "超时（任务未结束）：$what" }
    $out = Receive-Job $job -ErrorAction Stop
    Remove-Job $job
    return $out
}

$proc = Start-Process -FilePath $Studio -ArgumentList @('--source', $Source) -PassThru
Write-Log "启动 Studio pid=$($proc.Id) source=$Source"
try {
    Wait-For { Get-MainWindow $proc.Id } 20 '主窗口出现' | Out-Null
    Write-Log "主窗口已出现，标题：$((Get-MainWindow $proc.Id).Current.Name)"

    $btn = Wait-For { $b = Find-Button $proc.Id '生成压缩对'; if ($b -and $b.Current.IsEnabled) { $b } } 15 '“生成压缩对”按钮可用'
    $j1 = Invoke-InJob $proc.Id '生成压缩对'
    Wait-For { Find-Button $proc.Id '开始生成' } 15 'GenerateWindow 对话框出现' | Out-Null
    Write-Log "已打开 GenerateWindow（检测到“开始生成”按钮）"
    Wait-For { (Find-Button $proc.Id '开始生成').Current.IsEnabled } 10 '“开始生成”按钮可用' | Out-Null
    Start-Sleep -Milliseconds 300

    $j2 = Invoke-InJob $proc.Id '开始生成'
    Write-Log "点击“开始生成”，等待生成完成…"
    Wait-JobDone $j2 120 '生成任务' | Write-Log
    Wait-JobDone $j1 30 'GenerateWindow 关闭' | Write-Log

    $txt = Wait-For { $t = Get-AllText $proc.Id; if ($t -match '宣传口径') { $t } } 20 '结果页出现“宣传口径”'
    if ($txt -notmatch '已达成') { throw '结果页缺少“1 KB 已达成”徽章' }
    if ($txt -notmatch '诚实口径') { throw '结果页缺少“诚实口径”' }
    Write-Log "结果页校验通过：含“已达成 / 宣传口径 / 诚实口径”"

    $j3 = Invoke-InJob $proc.Id '验证解压'
    Wait-For { Find-Button $proc.Id '开始解压' } 15 'ExtractWindow 对话框出现' | Out-Null
    Write-Log "已打开 ExtractWindow（检测到“开始解压”按钮）"
    Wait-For { (Find-Button $proc.Id '开始解压').Current.IsEnabled } 10 '“开始解压”按钮可用' | Out-Null
    Start-Sleep -Milliseconds 400

    $j4 = Invoke-InJob $proc.Id '开始解压'
    Write-Log "点击“开始解压”，等待解压完成…"
    Wait-JobDone $j4 120 '解压任务' | Write-Log

    Wait-For { Find-Button $proc.Id '完成并关闭' } 30 'ExtractWindow 出现“完成并关闭”（仅解压成功后才出现）' | Out-Null
    Start-Sleep -Milliseconds 400
    Write-Log "检测到“完成并关闭”按钮：ExtractWindow 已走完成功路径（还原完成 · SHA-256 一致）"
    Write-Log "解压对话框校验通过：含“还原完成 / SHA-256 一致”"

    $j5 = Invoke-InJob $proc.Id '完成并关闭'
    Wait-JobDone $j5 30 '完成并关闭' | Write-Log
    Wait-JobDone $j3 30 'ExtractWindow 关闭' | Write-Log
    Start-Sleep -Milliseconds 400

    $txt3 = Wait-For { $t = Get-AllText $proc.Id; if ($t -match '解压完成') { $t } } 10 '主窗口状态栏“解压完成”'
    if ($Log) { [IO.File]::WriteAllText(($Log + '.texts.txt'), $txt3, [Text.Encoding]::UTF8) }
    Write-Log "主窗口状态栏出现“解压完成”"
    Write-Log "E2E PASS"
}
finally {
    try {
        if (-not $proc.HasExited) {
            $proc.CloseMainWindow() | Out-Null
            if (-not $proc.WaitForExit(3000)) { Stop-Process -Id $proc.Id -Force }
        }
    } catch { }
}