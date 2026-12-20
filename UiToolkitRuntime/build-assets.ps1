param(
    [string]$UnityEditor,
    [string]$Platforms,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$scriptRoot = $PSScriptRoot
$output = [IO.Path]::GetFullPath((Join-Path $scriptRoot '../OrbitRender/bin/Release/ui'))
$log = Join-Path $scriptRoot 'build-ui-assets.log'
$validPlatforms = @('windows-x64', 'linux-x64', 'macos')
$isWindowsHost = ([Environment]::GetEnvironmentVariable('OS') -eq 'Windows_NT')
$isMacHost = (!$isWindowsHost -and (Test-Path -LiteralPath '/System/Library/CoreServices/SystemVersion.plist'))
$hostPlatform = if ($isWindowsHost) { 'windows-x64' } elseif ($isMacHost) { 'macos' } else { 'linux-x64' }

function Resolve-UnityEditor {
    param(
        [string]$Requested,
        [string]$ProjectRoot
    )

    $candidates = New-Object System.Collections.Generic.List[string]
    if (![string]::IsNullOrWhiteSpace($Requested)) {
        $candidates.Add($Requested)
    }
    else {
        $environmentEditor = [Environment]::GetEnvironmentVariable('UNITY_EDITOR')
        if (![string]::IsNullOrWhiteSpace($environmentEditor)) {
            $candidates.Add($environmentEditor)
        }

        # Prefer the Hub editor matching this project before PATH: a `unity` command on
        # PATH can be the standalone Unity CLI wrapper, which rejects editor flags such as
        # -batchmode.
        $version = $null
        $versionFile = Join-Path $ProjectRoot 'ProjectSettings/ProjectVersion.txt'
        if (Test-Path -LiteralPath $versionFile -PathType Leaf) {
            $line = Get-Content -LiteralPath $versionFile |
                Where-Object { $_ -match '^\s*m_EditorVersion:\s*(\S+)' } |
                Select-Object -First 1
            if ($line -and ($line -match '^\s*m_EditorVersion:\s*(\S+)')) {
                $version = $Matches[1]
            }
        }

        if ($version) {
            if ($isWindowsHost) {
                $programFiles = [Environment]::GetEnvironmentVariable('ProgramFiles')
                if ($programFiles) {
                    $candidates.Add((Join-Path $programFiles "Unity/Hub/Editor/$version/Editor/Unity.exe"))
                }
                $programFilesX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
                if ($programFilesX86) {
                    $candidates.Add((Join-Path $programFilesX86 "Unity/Hub/Editor/$version/Editor/Unity.exe"))
                }
            }
            elseif ($isMacHost) {
                $candidates.Add("/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity")
                $homeDirectory = [Environment]::GetEnvironmentVariable('HOME')
                if ($homeDirectory) {
                    $candidates.Add((Join-Path $homeDirectory "Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity"))
                }
            }
            else {
                $homeDirectory = [Environment]::GetEnvironmentVariable('HOME')
                if ($homeDirectory) {
                    $candidates.Add((Join-Path $homeDirectory "Unity/Hub/Editor/$version/Editor/Unity"))
                }
                $candidates.Add("/opt/Unity/Hub/Editor/$version/Editor/Unity")
                $candidates.Add("/opt/unity/Editor/Unity")
                $candidates.Add('/opt/Unity/Editor/Unity')
            }
        }

        foreach ($name in @('Unity', 'unity-editor', 'Unity.exe')) {
            $command = Get-Command $name -ErrorAction SilentlyContinue
            if ($command -and $command.Source) {
                $candidates.Add($command.Source)
            }
        }
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    throw "Unity Editor not found. Pass -UnityEditor, set UNITY_EDITOR, or add Unity to PATH. Tried: $($candidates -join ', ')"
}

function Get-LatestSourceWriteTime {
    param([string]$ProjectRoot)

    $latest = [DateTime]::MinValue
    foreach ($relative in @('Assets', 'Packages', 'ProjectSettings')) {
        $directory = Join-Path $ProjectRoot $relative
        if (Test-Path -LiteralPath $directory -PathType Container) {
            $newest = Get-ChildItem -LiteralPath $directory -Recurse -File |
                Sort-Object LastWriteTimeUtc -Descending |
                Select-Object -First 1
            if ($newest -and $newest.LastWriteTimeUtc -gt $latest) {
                $latest = $newest.LastWriteTimeUtc
            }
        }
    }
    return $latest
}

if ([string]::IsNullOrWhiteSpace($Platforms)) {
    $Platforms = [Environment]::GetEnvironmentVariable('ORBIT_UI_TOOLKIT_PLATFORMS')
}
if ([string]::IsNullOrWhiteSpace($Platforms)) {
    $Platforms = 'current'
}

$Platforms = $Platforms.Trim()
if ($Platforms -ieq 'current') {
    $Platforms = $hostPlatform
}
elseif ($Platforms -ieq 'all') {
    $Platforms = 'windows-x64,linux-x64,macos'
}

$platformList = @($Platforms -split '[,;\s]+' |
    Where-Object { $_ } |
    ForEach-Object { $_.Trim() } |
    Select-Object -Unique)

if ($platformList.Count -eq 0) {
    throw 'No UI Toolkit platforms were selected.'
}
foreach ($platform in $platformList) {
    if ($validPlatforms -notcontains $platform) {
        throw "Unsupported UI Toolkit platform: $platform (expected windows-x64, linux-x64, macos, current, or all)"
    }
}

$sourceWriteTime = Get-LatestSourceWriteTime -ProjectRoot $scriptRoot
$platformsToBuild = @()
foreach ($platform in $platformList) {
    $bundle = Join-Path $output "$platform/ui.bundle"
    if ($Force -or !(Test-Path -LiteralPath $bundle -PathType Leaf)) {
        $platformsToBuild += $platform
        continue
    }
    if ($sourceWriteTime -gt (Get-Item -LiteralPath $bundle).LastWriteTimeUtc) {
        $platformsToBuild += $platform
    }
}

if ($platformsToBuild.Count -eq 0) {
    Write-Host "UI Toolkit bundles are up to date: $($platformList -join ', ')"
    exit 0
}

$UnityEditor = Resolve-UnityEditor -Requested $UnityEditor -ProjectRoot $scriptRoot

# Builds the selected ui.bundle targets into OrbitRender/bin/Release/ui.
$tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
$project = Join-Path $tempRoot ('OrbitRenderUiAssets-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $output | Out-Null

$previousOutput = [Environment]::GetEnvironmentVariable('ORBIT_UI_TOOLKIT_ASSET_OUTPUT')
$previousPlatforms = [Environment]::GetEnvironmentVariable('ORBIT_UI_TOOLKIT_PLATFORMS')
try {
    $null = New-Item -ItemType Directory -Path $project
    foreach ($directory in 'Assets', 'Packages', 'ProjectSettings') {
        Copy-Item -LiteralPath (Join-Path $scriptRoot $directory) -Destination $project -Recurse
    }

    [Environment]::SetEnvironmentVariable('ORBIT_UI_TOOLKIT_ASSET_OUTPUT', $output)
    [Environment]::SetEnvironmentVariable('ORBIT_UI_TOOLKIT_PLATFORMS', ($platformsToBuild -join ','))
    $unity = Start-Process -FilePath $UnityEditor -WindowStyle Hidden -PassThru -ArgumentList @(
        '-batchmode', '-nographics', '-quit', '-projectPath', "`"$project`"",
        '-executeMethod', 'BuildUiAssets.Build', '-logFile', "`"$log`"")
    $unity.WaitForExit()
    if ($unity.ExitCode -ne 0) {
        throw "Unity asset build failed ($($unity.ExitCode)). See $log"
    }
} finally {
    [Environment]::SetEnvironmentVariable('ORBIT_UI_TOOLKIT_ASSET_OUTPUT', $previousOutput)
    [Environment]::SetEnvironmentVariable('ORBIT_UI_TOOLKIT_PLATFORMS', $previousPlatforms)
    if (Test-Path -LiteralPath $project) {
        $resolvedProject = (Resolve-Path -LiteralPath $project).Path
        if ((Split-Path -Parent $resolvedProject) -eq $tempRoot -and $resolvedProject -eq $project) {
            Remove-Item -LiteralPath $resolvedProject -Recurse -Force
        }
    }
}

foreach ($platform in $platformList) {
    if (!(Test-Path -LiteralPath (Join-Path $output "$platform/ui.bundle"))) {
        throw "Missing ui.bundle for $platform. See $log"
    }
}
Write-Host "UI Toolkit bundles ready: $($platformList -join ', ')"
