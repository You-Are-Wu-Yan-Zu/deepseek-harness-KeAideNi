$ErrorActionPreference='Stop'
$displayName=(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json).displayName
$runner=Join-Path $PSScriptRoot "app\$displayName.exe"
. (Join-Path $PSScriptRoot 'Installation.ps1')
function Run-Probe([string]$flag){
    $pi=New-Object System.Diagnostics.ProcessStartInfo
    $pi.FileName=$runner
    $pi.Arguments=$flag
    $pi.CreateNoWindow=$true
    $pi.UseShellExecute=$false
    $pi.RedirectStandardOutput=$true
    $pi.RedirectStandardError=$true
    $pi.RedirectStandardInput=$true
    $pi.StandardOutputEncoding=[Text.Encoding]::UTF8
    $pi.StandardErrorEncoding=[Text.Encoding]::UTF8
    $p=[Diagnostics.Process]::Start($pi)
    if(!$p.WaitForExit(14000)){$p.Kill();throw '检查超时'}
    if($p.ExitCode -ne 0){throw $p.StandardError.ReadToEnd()}
    return $p.StandardOutput.ReadToEnd().Trim()
}
Write-Host "$displayName  /  自检" -ForegroundColor Cyan
try {
    Assert-DesktopPackage $PSScriptRoot
    $report=Run-Probe '--health' | ConvertFrom-Json
    Write-Host "当前会话：$($report.session)    本机主桌面：$($report.console)    Windows 子会话：$($report.child)"
    Write-Host "Windows 子会话功能开启：$($report.enabled)    已确认活动子桌面：$($report.childActive)"
    Write-Host "会话状态：$($report.childState)    查询错误：$($report.childQueryError)    当前为交互桌面：$($report.defaultDesktop)"
    if($report.childQueryError -eq 5){Write-Host 'Windows 拒绝查询子会话。请在原登录用户的主桌面双击检查，此结果不能证明会话已断开。' -ForegroundColor Yellow}
    elseif($report.childMissing){Write-Host 'Windows 保留了已失效的会话编号。重新打开本机窗口即可重试连接。' -ForegroundColor Yellow}
    elseif(!$report.childActive){Write-Host "当前未连接。打开「$displayName」即可连接。" -ForegroundColor Yellow}
    Write-Host (Run-Probe '--check-controls') -ForegroundColor Green
    $ax=Run-Probe '--check-windows' | ConvertFrom-Json
    Write-Host "本机 RDP 控件初始化：$($ax.activeX)    限定子会话：$($ax.childOnly)"
    Write-Host '该检查不登录 Windows，不截取桌面，也不发送输入。'
    if (!(Get-Command dsh.cmd -ErrorAction SilentlyContinue)) {throw '未找到 dsh.cmd，无法检查 Harness。'}
    Write-Host 'Harness 版本：' -NoNewline; & dsh.cmd --version
    if ($LASTEXITCODE -ne 0 -or !$env:DSH_HOME) {throw '无法定位 Harness 配置，请检查桌面版安装和 DSH_HOME。'}
    $state=Get-DesktopInstallState (Join-Path $env:DSH_HOME 'profiles\desktop') $PSScriptRoot
    if ($state.Problem) {throw "$($state.Problem) 请在完整解压目录运行「安装到DeepSeek.cmd」修复。"}
    if (!$state.Here) {throw "当前生效的是另一份插件：$($state.Source)。如要改用本目录，请重新运行安装。"}
    Write-Host "登记、目录链接、入口和程序版本核对通过：$($state.Target)" -ForegroundColor Green
} catch { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }
