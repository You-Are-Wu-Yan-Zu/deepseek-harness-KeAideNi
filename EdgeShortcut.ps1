param([ValidateSet('Enable','Restore','Choose')][string]$Action='Choose')
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Installation.ps1')
function Set-DesktopEdge([string]$Folder, [string]$BackupFolder, [string]$Mode) {
    $path=Join-Path $Folder 'Microsoft Edge.lnk'
    $backup=Join-Path $BackupFolder 'Microsoft Edge.lnk'
    $description='Microsoft Edge · 主桌面使用原配置，子桌面使用独立配置'
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw '当前用户桌面上没有 Microsoft Edge 快捷方式。' }
    $shell=New-Object -ComObject WScript.Shell
    $current=$shell.CreateShortcut($path)
    $ours=$current.Description -eq $description -and $current.Arguments -match '^--desktop-edge( desktop| taskbar)?$'
    $info=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $runner=Join-Path $PSScriptRoot ('app\'+$info.displayName+'.exe')
    if ($Mode -eq 'Restore' -and !$ours) {throw '此图标并非插件设置的入口，已保留。'}
    $original=if($ours){$backup}else{$path}
    if (![IO.File]::Exists($original)) {throw '找不到原快捷方式，已保留当前入口。'}
    $link=$shell.CreateShortcut($original)
    $edge=$link.TargetPath
    $allowed=@(
        "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
        "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe"
        "$env:LOCALAPPDATA\Microsoft\Edge\Application\msedge.exe"
    )
    if ($edge -notin $allowed -or ![IO.File]::Exists($edge) -or
        $link.Arguments -notmatch '^(?:--source-shortcut-location=(desktop|taskbar))?$') {
        throw '该图标含自定义参数或目标，已保留原样。'
    }
    $arg='--desktop-edge'
    if ($link.Arguments) {$arg+=' '+$link.Arguments.Split('=')[1]}
    $digest=(Get-FileHash -LiteralPath $path).Hash
    $temp=Join-Path $Folder ('edge-'+[guid]::NewGuid().ToString('N')+'.lnk')
    try {
        if ($Mode -eq 'Restore') {
            [IO.File]::Copy($backup,$temp)
        } else {
            Assert-DesktopPackage $PSScriptRoot
            if (!$ours) {
                [void][IO.Directory]::CreateDirectory($BackupFolder)
                if (![IO.File]::Exists($backup)) { [IO.File]::Copy($path,$backup) }
                if ((Get-FileHash -LiteralPath $backup).Hash -ne $digest) {throw '现有备份和原图标不同，已停止。'}
            }
            $next=$shell.CreateShortcut($temp)
            $next.TargetPath=$runner
            $next.Arguments=$arg
            $next.WorkingDirectory=Split-Path -LiteralPath $runner
            $next.IconLocation="$edge,0"
            $next.Description=$description
            $next.Save()
            $check=$shell.CreateShortcut($temp)
            if ($check.TargetPath -ne $runner -or $check.Arguments -ne $arg) {throw '新图标校验未通过。'}
        }
        if ((Get-FileHash -LiteralPath $path).Hash -ne $digest) {throw '图标已经变化，已停止。'}
        [IO.File]::Replace($temp,$path,[System.Management.Automation.Language.NullString]::Value)
    } finally {if (Test-Path -LiteralPath $temp) {Remove-Item -LiteralPath $temp}}
}
if ($MyInvocation.InvocationName -ne '.') {
    if ($Action -eq 'Choose') {
        Write-Host '调整当前用户桌面的 Microsoft Edge 图标。主桌面使用原配置，子桌面使用独立配置。'
        switch (Read-Host '输入 1 备份并启用，输入 2 恢复原图标，其他键退出') {
            '1' {$Action='Enable'}
            '2' {$Action='Restore'}
            default {exit 0}
        }
    }
    Set-DesktopEdge ([Environment]::GetFolderPath('DesktopDirectory')) (Join-Path $env:LOCALAPPDATA 'AivdDesk\EdgeShortcut') $Action
    Write-Host '桌面 Edge 快捷方式已更新。'
}
