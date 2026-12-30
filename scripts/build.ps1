#requires -Version 5.1
<#
.SYNOPSIS
    Build, test and publish PaperEdge with the project-local .NET SDK.
#>
[CmdletBinding()]
param(
    [ValidateSet('Restore', 'Build', 'Test', 'Publish', 'All')]
    [string]$Task = 'All'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $root '.tools\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    throw "Project-local .NET SDK was not found at $dotnet. Install .NET 10 SDK into .tools\dotnet or run with a global dotnet on PATH."
}
$tools = Join-Path $root '.tools'
$toolHome = Join-Path $tools 'dotnet-home'
# The Windows sandbox strips or blocks several profile locations for child processes.
# Keeping every tool cache inside the workspace makes builds reproducible and self-contained.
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
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
foreach ($dir in @($env:DOTNET_CLI_HOME, $env:APPDATA, $env:LOCALAPPDATA, $env:ProgramData, $env:TEMP,
        $env:NUGET_PACKAGES, $env:NUGET_HTTP_CACHE_PATH, $env:NUGET_PLUGINS_CACHE_PATH, $env:NUGET_SCRATCH)) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}

$solution = Join-Path $root 'PaperEdge.slnx'
$app = Join-Path $root 'src\PaperEdge.App\PaperEdge.App.csproj'
$tests = Join-Path $root 'tests\PaperEdge.Core.Tests\PaperEdge.Core.Tests.csproj'
$dist = Join-Path $root 'dist'

function Invoke-Dotnet {
    param([string[]]$Arguments)
    & $dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

if ($Task -in @('Restore', 'All')) {
    Invoke-Dotnet @('restore', $solution, '--nologo')
}
if ($Task -in @('Build', 'All')) {
    Invoke-Dotnet @('build', $solution, '-c', 'Release', '--no-restore', '--nologo')
}
if ($Task -in @('Test', 'All')) {
    Invoke-Dotnet @('test', $tests, '-c', 'Release', '--no-restore', '--nologo')
}
if ($Task -in @('Publish', 'All')) {
    $version = '1.0.19'

    # Folder-based publishes are the primary distribution: they need no .NET install and, unlike a
    # single-file self-contained bundle, never extract native files into %TEMP% at startup.
    $portable = Join-Path $dist 'PaperEdge-portable'
    $frameworkDependent = Join-Path $dist 'PaperEdge-win-x64-framework-dependent'
    $zip = Join-Path $dist "PaperEdge-v$version-win-x64-portable.zip"
    $legacySingleFile = Join-Path $dist 'PaperEdge-win-x64-selfcontained'
    # Pre-rename (v1.0.16 and earlier) portable folder. It is only read for one-time data migration.
    $legacyPortable = Join-Path $dist 'EdgeTodo-portable'

    New-Item -ItemType Directory -Force -Path $dist | Out-Null

    # Never start deleting a publish folder while the app is still running: a failed recursive
    # delete could leave a half-deleted portable folder. Also refuse while the old EdgeTodo.exe
    # is running from the legacy folder, because its data may be migrated by this publish.
    $running = @(Get-Process -Name 'PaperEdge', 'EdgeTodo' -ErrorAction SilentlyContinue)
    foreach ($process in $running) {
        $exePath = $null
        try { $exePath = $process.Path } catch { }
        if ($exePath -and (
                $exePath.StartsWith($portable, [System.StringComparison]::OrdinalIgnoreCase) -or
                $exePath.StartsWith($frameworkDependent, [System.StringComparison]::OrdinalIgnoreCase) -or
                $exePath.StartsWith($legacyPortable, [System.StringComparison]::OrdinalIgnoreCase))) {
            throw "PaperEdge/EdgeTodo is running from '$exePath'. Close it first (tray -> Exit); then run Publish again. Nothing was deleted or backed up."
        }
    }

    # When %LocalAppData% is not writable the app keeps its data beside the executable (data\ and
    # optionally portable.flag). That is real user data, not publish output. Snapshot it outside
    # dist before touching the publish folders, and restore it into the fresh build afterwards.
    # The zip is created before restoring so distributed archives never contain user data.
    $backupRoot = Join-Path $root '.user-data-backups'
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $preserved = @()
    foreach ($target in @($portable, $frameworkDependent)) {
        if (-not (Test-Path -LiteralPath $target)) { continue }
        $dataPath = Join-Path $target 'data'
        $flagPath = Join-Path $target 'portable.flag'
        if (-not (Test-Path -LiteralPath $dataPath) -and -not (Test-Path -LiteralPath $flagPath)) { continue }
        $backup = Join-Path $backupRoot ((Split-Path -Leaf $target) + '-' + $stamp)
        New-Item -ItemType Directory -Force -Path $backup | Out-Null
        if (Test-Path -LiteralPath $dataPath) {
            Copy-Item -LiteralPath $dataPath -Destination $backup -Recurse -Force
        }
        if (Test-Path -LiteralPath $flagPath) {
            Copy-Item -LiteralPath $flagPath -Destination $backup -Force
        }
        $preserved += [pscustomobject]@{ Target = $target; Backup = $backup }
        Write-Host "Preserved user data: $target -> $backup"
    }

    # One-time rename migration: if the new portable folder has no data yet but the old
    # EdgeTodo-portable folder does, snapshot the old data and restore it into PaperEdge-portable
    # after publishing. The old folder itself is left untouched for manual review/removal.
    $newPortableHasData = Test-Path -LiteralPath (Join-Path $portable 'data')
    $legacyDataPath = Join-Path $legacyPortable 'data'
    $legacyFlagPath = Join-Path $legacyPortable 'portable.flag'
    if (-not $newPortableHasData -and (Test-Path -LiteralPath $legacyDataPath)) {
        $legacyBackup = Join-Path $backupRoot ('EdgeTodo-portable-migrated-' + $stamp)
        New-Item -ItemType Directory -Force -Path $legacyBackup | Out-Null
        Copy-Item -LiteralPath $legacyDataPath -Destination $legacyBackup -Recurse -Force
        if (Test-Path -LiteralPath $legacyFlagPath) {
            Copy-Item -LiteralPath $legacyFlagPath -Destination $legacyBackup -Force
        }
        $preserved += [pscustomobject]@{ Target = $portable; Backup = $legacyBackup }
        Write-Host "Legacy EdgeTodo portable data will be migrated: $legacyPortable -> $portable (backup: $legacyBackup)"
    }

    foreach ($path in @($portable, $frameworkDependent, $legacySingleFile)) {
        if (Test-Path -LiteralPath $path) {
            $full = [System.IO.Path]::GetFullPath($path)
            if (-not $full.StartsWith([System.IO.Path]::GetFullPath($dist) + [System.IO.Path]::DirectorySeparatorChar)) {
                throw "Refusing to remove a publish directory outside dist: $full"
            }
            Remove-Item -LiteralPath $full -Recurse -Force
        }
    }
    # Drop zips from older versions so dist only ever contains the current portable archive.
    # EdgeTodo-v*.zip belongs to the pre-rename releases; archives never contain user data.
    Get-ChildItem -LiteralPath $dist -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^(PaperEdge|EdgeTodo)-v.+win-x64-portable\.zip$' } |
        Remove-Item -Force

    Invoke-Dotnet @('publish', $app, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=false', '-p:DebugType=none', '-p:DebugSymbols=false', '-o', $portable, '--nologo')
    Invoke-Dotnet @('publish', $app, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
        '-p:PublishSingleFile=false', '-p:DebugType=none', '-p:DebugSymbols=false', '-o', $frameworkDependent, '--nologo')

    Compress-Archive -Path (Join-Path $portable '*') -DestinationPath $zip -CompressionLevel Optimal -Force

    foreach ($item in $preserved) {
        $dataSource = Join-Path $item.Backup 'data'
        if (Test-Path -LiteralPath $dataSource) {
            Copy-Item -LiteralPath $dataSource -Destination $item.Target -Recurse -Force
        }
        $flagSource = Join-Path $item.Backup 'portable.flag'
        if (Test-Path -LiteralPath $flagSource) {
            Copy-Item -LiteralPath $flagSource -Destination $item.Target -Force
        }
        Write-Host "Restored user data:  $($item.Target)"
    }
    if ($preserved.Count -gt 0) {
        Write-Host "User data safety backups: $backupRoot"
    }
    Write-Host "Published portable folder: $portable"
    Write-Host "Published portable zip:    $zip"
    Write-Host "Published framework-dependent folder: $frameworkDependent"
}
