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
$project = $PSScriptRoot
$output = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../OrbitRender/bin/Release/ui'))
New-Item -ItemType Directory -Force -Path $output | Out-Null
$log = Join-Path $PSScriptRoot 'build-ui-assets.log'

$env:ORBIT_UI_TOOLKIT_ASSET_OUTPUT = $output
# Unity is a GUI-subsystem exe: call it through Start-Process to get its exit code.
$unity = Start-Process -FilePath $UnityEditor -Wait -PassThru -ArgumentList @(
    '-batchmode', '-nographics', '-quit', '-projectPath', "`"$project`"",
    '-executeMethod', 'BuildUiAssets.Build', '-logFile', "`"$log`"")
if ($unity.ExitCode -ne 0) {
    throw "Unity asset build failed ($($unity.ExitCode)). See $log"
}

foreach ($platform in 'windows-x64', 'linux-x64', 'macos') {
    if (!(Test-Path -LiteralPath (Join-Path $output "$platform/ui.bundle"))) {
        throw "Missing ui.bundle for $platform. See $log"
    }
}
