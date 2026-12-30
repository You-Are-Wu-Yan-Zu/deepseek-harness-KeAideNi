$ErrorActionPreference='Stop'
$displayName=(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json).displayName
$runner=Join-Path $PSScriptRoot "app\$displayName.exe"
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
    $report=Run-Probe '--health' | ConvertFrom-Json
    Write-Host "当前会话：$($report.session)    本机主桌面：$($report.console)    Windows 子会话：$($report.child)"
    Write-Host "Windows 子会话功能开启：$($report.enabled)    已确认活动子桌面：$($report.childActive)"
    Write-Host "会话状态：$($report.childState)    查询错误：$($report.childQueryError)    当前为交互桌面：$($report.defaultDesktop)"
    if($report.childQueryError -eq 5){Write-Host 'Windows 拒绝查询子会话。请在原登录用户的主桌面双击检查，此结果不能证明会话已断开。' -ForegroundColor Yellow}
    elseif(!$report.childActive){Write-Host "当前未连接。打开「$displayName」即可连接。" -ForegroundColor Yellow}
    Write-Host (Run-Probe '--check-controls') -ForegroundColor Green
    $ax=Run-Probe '--check-windows' | ConvertFrom-Json
    Write-Host "本机 RDP 控件初始化：$($ax.activeX)    限定子会话：$($ax.childOnly)"
    Write-Host '该检查不登录 Windows，不截取桌面，也不发送输入。'
    if(Get-Command dsh.cmd -ErrorAction SilentlyContinue){Write-Host 'Harness 版本：' -NoNewline; & dsh.cmd --version}
    if($env:DSH_HOME){
        $manifest=Join-Path $env:DSH_HOME 'profiles\desktop\package.json'
        if(Test-Path -LiteralPath $manifest){
            $m=Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json
            Write-Host "已加入 desktop 插件列表：$($m.dsh.profile.bundles -contains '@local/aivd-desk')"
        }
    }
} catch { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }
