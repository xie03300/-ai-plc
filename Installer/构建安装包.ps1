# 一键构建安装包
#
# 用法(在 PowerShell 里执行):
#   powershell -ExecutionPolicy Bypass -File 构建安装包.ps1
#
# 需要:
#   1) .NET SDK 或 .NET Framework 编译工具链(dotnet build 能编译 net48 即可)
#   2) Inno Setup 6(https://jrsoftware.org/isdl.php),未安装时只会产出 exe,不会生成安装包

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

# 1. 定位 dotnet(优先用户目录下的 SDK,避免 PATH 里只有运行时)
$candidates = @(
    (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'),
    (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),
    ((Get-Command dotnet -ErrorAction SilentlyContinue).Source)
) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }

$dotnet = $null
foreach ($candidate in $candidates) {
    & $candidate --list-sdks 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) {
        $dotnet = $candidate
        break
    }
}
if (-not $dotnet) {
    throw '找不到带 SDK 的 dotnet,请先安装 .NET SDK。'
}

# 2. 编译 Release
$uiProject = Join-Path $root '..\Ui\TiaOpennessController.Ui.csproj'
Write-Host '== 编译界面工程(Release)==' -ForegroundColor Cyan
& $dotnet build $uiProject -c Release
if ($LASTEXITCODE -ne 0) { throw '编译失败。' }

$exe = Join-Path $root '..\Ui\bin\Release\net48\LogicVerse.exe'
Write-Host ('产物:' + (Resolve-Path $exe)) -ForegroundColor Green

# 3. 打包
$iscc = @(
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1

if (-not $iscc) {
    $iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source
}

if ($iscc) {
    Write-Host '== 生成安装包 ==' -ForegroundColor Cyan
    & $iscc (Join-Path $root 'LogicVerse.iss')
    if ($LASTEXITCODE -eq 0) {
        Write-Host ('安装包在:' + (Join-Path $root 'output')) -ForegroundColor Green
    }
}
else {
    Write-Host ''
    Write-Host '未检测到 Inno Setup 6,已跳过打包。' -ForegroundColor Yellow
    Write-Host '安装 Inno Setup 后重新运行本脚本,或手动执行:'
    Write-Host ('  ISCC.exe "' + (Join-Path $root 'LogicVerse.iss') + '"')
}
