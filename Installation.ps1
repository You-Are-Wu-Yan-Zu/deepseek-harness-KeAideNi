# Shared by Install.ps1 and Check.ps1. Check both the manifest and the link that Harness loads.
function Get-DesktopInstallState([string]$ProfileDirectory, [string]$SourceRoot) {
    $id='@local/aivd-desk'
    $manifest=Get-Content -LiteralPath (Join-Path $ProfileDirectory 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $entry=[string]$manifest.dependencies.$id
    $registered=$manifest.dsh.profile.bundles -contains $id
    $base=Join-Path $ProfileDirectory 'node_modules\@local\aivd-desk'
    $declared=$null
    if ($entry.StartsWith('link:') -and $entry.Length -gt 5) {
        $path=$entry.Substring(5)
        if (![IO.Path]::IsPathRooted($path)) { $path=Join-Path $ProfileDirectory $path }
        $declared=[IO.Path]::GetFullPath($path).TrimEnd('\')
    }
    $linked=$null
    if (Test-Path -LiteralPath $base -PathType Container) {
        $item=Get-Item -LiteralPath $base -Force
        if ($item.Target) {
            $target=[string](@($item.Target)[0])
            if (![IO.Path]::IsPathRooted($target)) { $target=Join-Path $item.Parent.FullName $target }
            $linked=[IO.Path]::GetFullPath($target).TrimEnd('\')
        }
    }
    $problem=$null
    if (!$registered) { $problem='尚未登记到 Harness 的 desktop 配置。' }
    elseif (!$declared -or !(Test-Path -LiteralPath $declared -PathType Container)) { $problem='已登记，但原安装目录不存在或并非本地链接。' }
    elseif (!$linked -or $linked -ne $declared) { $problem='已登记，但 Harness 插件目录链接缺失或目标不一致。' }
    else {
        try { Assert-DesktopPackage $base } catch { $problem=$_.Exception.Message }
    }
    [pscustomobject]@{ Registered=$registered; Source=$declared; Target=$linked; Problem=$problem
        Here=(!$problem -and $linked -eq [IO.Path]::GetFullPath($SourceRoot).TrimEnd('\')) }
}
function Assert-DesktopPackage([string]$Directory) {
    $info=Get-Content -LiteralPath (Join-Path $Directory 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($info.name -ne '@local/aivd-desk' -or $info.exports.'.' -ne './index.js' -or $info.displayName -ne '屏幕面前可爱的你记得开心一点') { throw '插件入口或名称不匹配。' }
    $binary='app\'+$info.displayName
    foreach ($f in @('index.js','cordis.patch.yml','icon.svg','locale\zh.json','locale\en.json','app\MSTSCLib.dll','app\AxMSTSCLib.dll',"$binary.exe","$binary.dll","$binary.runtimeconfig.json","$binary.deps.json")) {
        $file=Join-Path $Directory $f
        if (![IO.File]::Exists($file) -or (Get-Item -LiteralPath $file).Length -eq 0) { throw "插件文件缺失：$f。请重新完整解压。" }
    }
    $deps=Get-Content -LiteralPath (Join-Path $Directory "$binary.deps.json") -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($deps.libraries.PSObject.Properties.Name -notcontains ($info.displayName+'/'+$info.version)) { throw '程序和插件版本不一致。请完整解压同一版本。' }
}
