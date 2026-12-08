param(
    [string]$UnityEditor = 'C:\Program Files\Unity\Hub\Editor\6000.3.25f1\Editor\Unity.exe'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (!(Test-Path -LiteralPath $UnityEditor)) {
    throw "Unity Editor not found: $UnityEditor"
}

# Builds ui.bundle for Windows, Linux and macOS into OrbitRender/bin/Release/ui.
# Requires Unity build support modules for all three standalone targets.
$tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
$project = Join-Path $tempRoot ('OrbitRenderUiAssets-' + [Guid]::NewGuid().ToString('N'))
$output = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../OrbitRender/bin/Release/ui'))
New-Item -ItemType Directory -Force -Path $output | Out-Null
$log = Join-Path $PSScriptRoot 'build-ui-assets.log'

$previousOutput = $env:ORBIT_UI_TOOLKIT_ASSET_OUTPUT
try {
    $null = New-Item -ItemType Directory -Path $project
    foreach ($directory in 'Assets', 'Packages', 'ProjectSettings') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $directory) -Destination $project -Recurse
    }

    $env:ORBIT_UI_TOOLKIT_ASSET_OUTPUT = $output
    $unity = Start-Process -FilePath $UnityEditor -WindowStyle Hidden -PassThru -ArgumentList @(
        '-batchmode', '-nographics', '-quit', '-projectPath', "`"$project`"",
        '-executeMethod', 'BuildUiAssets.Build', '-logFile', "`"$log`"")
    $unity.WaitForExit()
    if ($unity.ExitCode -ne 0) {
        throw "Unity asset build failed ($($unity.ExitCode)). See $log"
    }
} finally {
    $env:ORBIT_UI_TOOLKIT_ASSET_OUTPUT = $previousOutput
    if (Test-Path -LiteralPath $project) {
        $resolvedProject = (Resolve-Path -LiteralPath $project).Path
        if ((Split-Path -Parent $resolvedProject) -eq $tempRoot -and $resolvedProject -eq $project) {
            Remove-Item -LiteralPath $resolvedProject -Recurse -Force
        }
    }
}

foreach ($platform in 'windows-x64', 'linux-x64', 'macos') {
    if (!(Test-Path -LiteralPath (Join-Path $output "$platform/ui.bundle"))) {
        throw "Missing ui.bundle for $platform. See $log"
    }
}
