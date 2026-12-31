param([string]$ShortcutDirectory = [Environment]::GetFolderPath('DesktopDirectory'))
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
. (Join-Path $root 'Installation.ps1')
$profileName='desktop'
$packageName='@local/aivd-desk'
function New-DesktopLink {
    try {
        if (!(Test-Path -LiteralPath $ShortcutDirectory -PathType Container)) {throw '未找到桌面目录。'}
        $oldTarget=if ($state.Source){Join-Path $state.Source "app\$displayName.exe"}
        try { Set-ChildBrowserLink $ShortcutDirectory $runner $oldTarget }
        catch { Write-Warning "未能添加「子桌面浏览器」：$($_.Exception.Message)" }
        $linkFile=Join-Path $ShortcutDirectory "$displayName.lnk"
        $shell=New-Object -ComObject WScript.Shell
        $shortcut=$shell.CreateShortcut($linkFile)
        if (Test-Path -LiteralPath $linkFile) {
            if ($shortcut.TargetPath -eq $runner) {return}
            if ($shortcut.Arguments -or ($shortcut.TargetPath -ne $oldTarget -and
                ((Test-Path -LiteralPath $shortcut.TargetPath) -or [IO.Path]::GetFileName($shortcut.TargetPath) -ne "$displayName.exe"))) {
                Write-Warning "已保留其他同名快捷方式，请核对它的目标：$linkFile"
                return
            }
        }
        $shortcut.TargetPath=$runner
        $shortcut.WorkingDirectory=Split-Path -LiteralPath $runner
        $shortcut.Description=$displayName
        $shortcut.Save()
        Write-Host "桌面快捷方式：$displayName"
    } catch {
        Write-Warning "插件已安装，快捷方式未创建。请为 $runner 手动创建桌面快捷方式。$($_.Exception.Message)"
    }
}
try {
    $displayName=(Get-Content -LiteralPath (Join-Path $root 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json).displayName
    $runner=Join-Path $root "app\$displayName.exe"
    Write-Host $displayName -ForegroundColor Cyan
    $cli=(Get-Command dsh.cmd -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $version=& $cli --version
    if ($LASTEXITCODE -ne 0) {throw '无法读取 Harness 版本。'}
    if (!$env:DSH_HOME) {throw '未设置 DSH_HOME。请在 Harness 插件管理中安装本地目录。'}
    $profileDir=Join-Path $env:DSH_HOME 'profiles\desktop'
    $manifest=Join-Path $profileDir 'package.json'
    $before=Get-Content -LiteralPath $manifest -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($before.name -ne 'dsh-profile-desktop') {throw '本机 desktop 配置与适配版本不同，请改用图形界面安装。'}
    Assert-DesktopPackage $root
    if ($root -match '[%&!^<>"]') {throw '请将插件放在更简单的目录，再尝试安装。'}
    $state=Get-DesktopInstallState $profileDir $root
    if ($state.Here) {
        New-DesktopLink
        Write-Host "已安装，链接和文件已核对：$root" -ForegroundColor Green
        exit 0
    }
    if ($state.Registered) {
        if ($state.Problem) { Write-Warning $state.Problem }
        Write-Host "原安装来源：$($state.Source)"
        Write-Host '确认后会备份配置，并将插件链接修复到下方安装来源。'
    }
    Write-Host "DeepSeek Harness $version  /  本机桌面版" -ForegroundColor Cyan
    Write-Host "安装来源：$root"
    Write-Host "目标配置：$profileDir"
    Write-Host "将安装本地插件并创建「$displayName」桌面快捷方式。请先退出 Harness，安装后保留本文件夹。"
    if ((Read-Host '输入 Y 安装或修复，其他键退出') -ne 'Y') {Write-Host '已取消，没有修改配置。';exit 0}
    $backup=Join-Path $profileDir ('aivd-before-'+[DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff'))
    [void](New-Item -Path $backup -ItemType Directory)
    foreach($f in 'package.json','pnpm-lock.yaml','cordis.patch.yml','pnpm-workspace.yaml') {
        $oldFile=Join-Path $profileDir $f
        if(Test-Path -LiteralPath $oldFile){Copy-Item -LiteralPath $oldFile -Destination $backup}
    }
    Write-Host "配置备份：$backup"
    $source='link:'+$root.Replace('\','/')
    & $cli plugin --profile $profileName add $source --offline --ignore-scripts
    if ($LASTEXITCODE -ne 0) {throw '离线安装未成功，请在 Harness 插件管理中安装本地目录。'}
    $after=Get-DesktopInstallState $profileDir $root
    if (!$after.Here) {throw "链接核对失败。$($after.Problem) 配置备份：$backup"}
    New-DesktopLink
    Write-Host "已安装「$displayName」。重新打开 Harness，输入：请调用 desk_open 打开本机虚拟桌面。" -ForegroundColor Green
} catch {Write-Host $_.Exception.Message -ForegroundColor Yellow;exit 1}
