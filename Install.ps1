param([string]$ShortcutDirectory = [Environment]::GetFolderPath('DesktopDirectory'))
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$profileName='desktop'
$packageName='@local/aivd-desk'
function New-DesktopLink {
    try {
        if (!(Test-Path -LiteralPath $ShortcutDirectory -PathType Container)) {throw '未找到桌面目录。'}
        $linkFile=Join-Path $ShortcutDirectory "$displayName.lnk"
        if (Test-Path -LiteralPath $linkFile) {
            Write-Host "已保留现有同名快捷方式：$linkFile"
            return
        }
        $shell=New-Object -ComObject WScript.Shell
        $shortcut=$shell.CreateShortcut($linkFile)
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
    if (!(Test-Path -LiteralPath $runner -PathType Leaf)) {throw '请先完整解压插件。'}
    if ($root -match '[%&!^<>"]') {throw '请将插件放在更简单的目录，再尝试安装。'}
    if ($before.dsh.profile.bundles -contains $packageName) {
        Write-Host "已安装：$($before.dependencies.$packageName)" -ForegroundColor Green
        Write-Host '若工具不可见，请检查插件管理中的启用状态。'
        exit 0
    }
    Write-Host "DeepSeek Harness $version  /  本机桌面版" -ForegroundColor Cyan
    Write-Host "安装来源：$root"
    Write-Host "目标配置：$profileDir"
    Write-Host "将安装本地插件并创建「$displayName」桌面快捷方式。请先退出 Harness，安装后保留本文件夹。"
    if ((Read-Host '输入 Y 安装，其他键退出') -ne 'Y') {exit 0}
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
    $after=Get-Content -LiteralPath $manifest -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($after.dsh.profile.bundles -notcontains $packageName) {throw '未在 desktop 配置中找到插件。'}
    New-DesktopLink
    Write-Host "已安装「$displayName」。重新打开 Harness，输入：请调用 desk_open 打开本机虚拟桌面。" -ForegroundColor Green
} catch {Write-Host $_.Exception.Message -ForegroundColor Yellow;exit 1}
