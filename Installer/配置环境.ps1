#
# 手动/安装时使用的环境配置入口。
#
# 真正的修复逻辑只有一份,在 LogicVerse.exe 的 --fix-env 模式里(EnvironmentFixer)。
# 这个脚本只负责:以管理员身份调用它,再把结果打印出来。避免两套实现各改各的、行为漂移。
#
# 用法:右键"以管理员身份运行 PowerShell",然后执行:
#   powershell -ExecutionPolicy Bypass -File "配置环境.ps1"
# 完成之后需要【注销并重新登录 Windows】,组权限才会生效。

param(
    [string]$ExePath = (Join-Path $PSScriptRoot 'LogicVerse.exe'),
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ExePath)) {
    Write-Host ('找不到 LogicVerse.exe: ' + $ExePath) -ForegroundColor Red
    exit 1
}

$resultPath = Join-Path $env:TEMP ('LogicVerseFix-' + [guid]::NewGuid().ToString('N') + '.txt')

try {
    # --fix-env 是隐藏模式,不会打开主界面;需要管理员权限,这里统一提权
    $process = Start-Process -FilePath $ExePath `
        -ArgumentList ('--fix-env --result "' + $resultPath + '"') `
        -Verb RunAs -WindowStyle Hidden -Wait -PassThru
}
catch {
    Write-Host ('无法启动修复进程(可能取消了管理员授权): ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}

$steps = @()
if (Test-Path -LiteralPath $resultPath) {
    $steps = @(Get-Content -LiteralPath $resultPath -Encoding UTF8)
    Remove-Item -LiteralPath $resultPath -Force -ErrorAction SilentlyContinue
}

if ($steps.Count -eq 0) {
    Write-Host ('修复进程没有返回结果(退出码 ' + $process.ExitCode + ')。') -ForegroundColor Red
    exit 1
}

$failed = $false
foreach ($line in $steps) {
    $parts = $line.Split('|')
    if ($parts.Count -lt 3) { continue }

    $status = $parts[0]
    $title = $parts[1]
    $detail = $parts[2]

    if ($status -eq 'FAIL') {
        $failed = $true
        Write-Host ('  [失败] ' + $title + ': ' + $detail) -ForegroundColor Red
    }
    elseif ($status -eq 'OK') {
        Write-Host ('  [成功] ' + $title + ': ' + $detail) -ForegroundColor Green
    }
    else {
        Write-Host ('  [提示] ' + $title + ': ' + $detail) -ForegroundColor Yellow
    }
}

Write-Host ''
Write-Host '如果权限组是新加入的,请注销并重新登录 Windows 后再启动软件。' -ForegroundColor Cyan

if ($failed) { exit 1 }
exit 0
