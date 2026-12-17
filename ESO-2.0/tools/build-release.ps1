# 一键构建两个交付版本（A 只读虚拟目录 / B 可写虚拟目录）
# 用法：pwsh -NoProfile -ExecutionPolicy Bypass -File tools\build-release.ps1
$ErrorActionPreference = "Stop"
& (Join-Path $PSScriptRoot "build-editions.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
