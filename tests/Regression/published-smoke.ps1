param(
    [string]$Executable = 'publish\CacheCleaner.exe',
    [string]$OutputDirectory = (Join-Path $env:TEMP 'cachecleaner-smoke'),
    [int]$TimeoutSeconds = 120
)
# 发布产物冒烟：启动真实的单文件 exe，带 --smoke 参数。
# 程序自己离屏建出主窗口与每个页面并截图，写出报告后退出，退出码 0 表示全部通过。
# 全程不扫描、不清理、不保存设置，桌面上不会出现窗口。
#   用法：powershell -NoProfile -ExecutionPolicy Bypass -File tests\Regression\published-smoke.ps1
$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$exe = if ([IO.Path]::IsPathRooted($Executable)) { $Executable } else { Join-Path $workspace $Executable }
if (!(Test-Path $exe)) { throw "找不到发布产物 $exe，先执行 dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$report = Join-Path $OutputDirectory 'smoke-report.txt'
if (Test-Path $report) { Remove-Item $report }

$process = Start-Process -FilePath $exe -ArgumentList '--smoke', "`"$OutputDirectory`"" -PassThru
try {
    if (!$process.WaitForExit($TimeoutSeconds * 1000)) { throw "自检 $TimeoutSeconds 秒内没有结束" }
} finally {
    # 只结束本脚本启动的进程。
    if (!$process.HasExited) { Stop-Process -Id $process.Id -Force }
}

if (!(Test-Path $report)) { throw "自检没有写出报告（退出码 $($process.ExitCode)）" }
Get-Content $report -Encoding UTF8 | ForEach-Object { Write-Output $_ }
if ($process.ExitCode -ne 0) { throw "自检失败（退出码 $($process.ExitCode)），截图与报告在 $OutputDirectory" }
Write-Output "PUBLISHED_SMOKE_OK：截图与报告在 $OutputDirectory"
