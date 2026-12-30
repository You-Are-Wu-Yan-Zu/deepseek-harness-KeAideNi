$ErrorActionPreference = 'Stop'
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('aivddesk-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $tempRoot)
$env:DOTNET_CLI_HOME = $tempRoot
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
dotnet publish (Join-Path $PSScriptRoot 'src\AivdDesk.csproj') -c Release --artifacts-path $tempRoot --source $tempRoot -o (Join-Path $PSScriptRoot 'app') --nologo
exit $LASTEXITCODE
