param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Install', 'Uninstall', 'Status')]
    [string]$Action,
    [string]$ExePath = ''
)

$ErrorActionPreference = 'Stop'
$TaskName = 'ESO Studio Persistent Mount'

function WriteResult([bool]$ok, [string]$message) {
    [pscustomobject]@{
        ok = $ok
        task = $TaskName
        message = $message
    } | ConvertTo-Json -Compress
}

try {
    switch ($Action) {
        'Install' {
            if ([string]::IsNullOrWhiteSpace($ExePath) -or -not (Test-Path -LiteralPath $ExePath)) {
                throw "Eso.Studio.exe 不存在：$ExePath"
            }

            $userId = [Security.Principal.WindowsIdentity]::GetCurrent().Name
            $taskAction = New-ScheduledTaskAction -Execute $ExePath -Argument '--persist-mount'
            $trigger = New-ScheduledTaskTrigger -AtLogOn -User $userId
            $principal = New-ScheduledTaskPrincipal -UserId $userId -LogonType Interactive -RunLevel Highest
            $settings = New-ScheduledTaskSettingsSet `
                -StartWhenAvailable `
                -AllowStartIfOnBatteries `
                -DontStopIfGoingOnBatteries `
                -MultipleInstances IgnoreNew `
                -ExecutionTimeLimit (New-TimeSpan -Minutes 10)

            Register-ScheduledTask `
                -TaskName $TaskName `
                -Action $taskAction `
                -Trigger $trigger `
                -Principal $principal `
                -Settings $settings `
                -Description 'ESO Studio：登录后恢复已登记的 ESO2/ESO3 磁盘挂载。' `
                -Force | Out-Null

            WriteResult $true 'registered'
        }
        'Uninstall' {
            $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
            if ($null -ne $task) {
                Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
                WriteResult $true 'unregistered'
            }
            else {
                WriteResult $true 'absent'
            }
        }
        'Status' {
            $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
            if ($null -eq $task) {
                WriteResult $true 'absent'
            }
            else {
                $actionInfo = @($task.Actions)[0]
                WriteResult $true ("state={0}; runLevel={1}; execute={2}; arguments={3}" -f `
                    $task.State, $task.Principal.RunLevel, $actionInfo.Execute, $actionInfo.Arguments)
            }
        }
    }
}
catch {
    WriteResult $false $_.Exception.Message
    exit 1
}
