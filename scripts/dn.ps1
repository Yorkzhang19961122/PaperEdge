#requires -Version 5.1
# Developer helper: run the workspace-local dotnet with a self-contained, sandbox-friendly environment.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $root '.tools'
$toolHome = Join-Path $tools 'dotnet-home'
$env:DOTNET_ROOT = Join-Path $tools 'dotnet'
$env:DOTNET_CLI_HOME = $toolHome
$env:HOME = $toolHome
$env:USERPROFILE = $toolHome
$env:APPDATA = Join-Path $toolHome 'AppData\Roaming'
$env:LOCALAPPDATA = Join-Path $toolHome 'AppData\Local'
$env:ProgramData = Join-Path $toolHome 'ProgramData'
$env:TEMP = Join-Path $tools 'tmp'
$env:TMP = Join-Path $tools 'tmp'
$env:NUGET_PACKAGES = Join-Path $tools 'nuget\packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $tools 'nuget\http-cache'
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $tools 'nuget\plugins'
$env:NUGET_SCRATCH = Join-Path $tools 'nuget\scratch'
if (-not $env:ProgramFiles) { $env:ProgramFiles = 'C:\Program Files' }
if (-not $env:CommonProgramFiles) { $env:CommonProgramFiles = 'C:\Program Files\Common Files' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
foreach ($dir in @($env:DOTNET_CLI_HOME, $env:APPDATA, $env:LOCALAPPDATA, $env:ProgramData, $env:TEMP,
        $env:NUGET_PACKAGES, $env:NUGET_HTTP_CACHE_PATH, $env:NUGET_PLUGINS_CACHE_PATH, $env:NUGET_SCRATCH)) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}
$dotnet = Join-Path $tools 'dotnet\dotnet.exe'
& $dotnet @args
exit $LASTEXITCODE
