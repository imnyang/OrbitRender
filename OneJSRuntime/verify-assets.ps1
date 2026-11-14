param([string]$UnityEditor = 'C:\Program Files\Unity\Hub\Editor\6000.3.25f1\Editor\Unity.exe')
$ErrorActionPreference = 'Stop'
$workspace = Split-Path $PSScriptRoot -Parent
$editorVersion = (Get-Item -LiteralPath $UnityEditor).VersionInfo.ProductVersion.Split('_')[0].Split(' ')[0]
$project = Join-Path $workspace "packages/OneJSAssets-$editorVersion"
if (!(Test-Path -LiteralPath "$project/Assets/Editor")) { throw 'Run build-assets.ps1 first.' }
Copy-Item -LiteralPath "$PSScriptRoot/Editor/VerifyOverlayAssets.cs" -Destination "$project/Assets/Editor/VerifyOverlayAssets.cs" -Force
Copy-Item -LiteralPath "$PSScriptRoot/OverlayAssets.cs" -Destination "$project/Assets/OverlayAssets.cs" -Force
$env:ORBIT_OVERLAY_TEST_BUNDLE = Join-Path $PSScriptRoot 'bin/Release/onejs/assets/windows-x64/ui.bundle'
$testLog = Join-Path $project 'verify-assets.log'
$process = Start-Process -FilePath $UnityEditor -ArgumentList @('-batchmode', '-nographics', '-quit', '-projectPath', "`"$project`"", '-executeMethod', 'VerifyOverlayAssets.Run', '-logFile', "`"$testLog`"") -WindowStyle Hidden -PassThru
$process.WaitForExit()
if ($process.ExitCode -ne 0) { throw "Asset lifecycle regression failed: $testLog" }
$result = Select-String -LiteralPath $testLog -Pattern 'OrbitRender asset lifecycle PASS:'
if (!$result) { throw "Asset lifecycle regression did not finish: $testLog" }
Write-Output $result.Line
