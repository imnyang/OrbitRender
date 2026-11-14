param([string]$UnityEditor = 'C:\Program Files\Unity\Hub\Editor\6000.3.25f1\Editor\Unity.exe', [switch]$CaptureLayout)
$ErrorActionPreference = 'Stop'
$workspace = Split-Path $PSScriptRoot -Parent
& dotnet run --project "$PSScriptRoot/Checks/ExportPortChecks.csproj" -- $workspace
if ($LASTEXITCODE -ne 0) { throw 'Export option parity checks failed.' }
$editorVersion = (Get-Item -LiteralPath $UnityEditor).VersionInfo.ProductVersion.Split('_')[0].Split(' ')[0]
$project = Join-Path $workspace "packages/OneJSExportChecks-$editorVersion"
New-Item -ItemType Directory -Force -Path "$project/Assets/Plugins", "$project/Assets/Editor", "$project/Packages", "$project/ProjectSettings" | Out-Null
Set-Content -LiteralPath "$project/Packages/manifest.json" -Value '{"dependencies":{"com.unity.modules.uielements":"1.0.0","com.unity.modules.assetbundle":"1.0.0","com.unity.modules.imageconversion":"1.0.0"}}'
Set-Content -LiteralPath "$project/ProjectSettings/ProjectVersion.txt" -Value "m_EditorVersion: $editorVersion"
foreach ($name in @('OrbitRender.OneJS.dll', 'OneJS.Common.dll', 'OneJS.CustomStyleSheets.6.3.dll', 'ExCSS.Unity.dll')) {
    Copy-Item -LiteralPath "$PSScriptRoot/bin/Release/$name" -Destination "$project/Assets/Plugins/$name" -Force
}
$managed = 'L:/SteamLibrary/steamapps/common/A Dance of Fire and Ice/A Dance of Fire and Ice_Data/Managed'
foreach ($name in @('Unity.Mathematics.dll', 'Unity.Collections.dll', 'Unity.Collections.LowLevel.ILSupport.dll', 'Unity.Burst.dll', 'Unity.Burst.Unsafe.dll')) {
    Copy-Item -LiteralPath "$managed/$name" -Destination "$project/Assets/Plugins/$name" -Force
}
Copy-Item -LiteralPath "$PSScriptRoot/Editor/VerifyNativeExport.cs" -Destination "$project/Assets/Editor/VerifyNativeExport.cs" -Force
$env:ORBIT_EXPORT_TEST_ROOT = $workspace
$testLog = Join-Path $project 'verify-export.log'
$env:ORBIT_EXPORT_CAPTURE_LAYOUT = if ($CaptureLayout) { '1' } else { '' }
$editorArguments = @('-batchmode', '-quit', '-projectPath', "`"$project`"", '-executeMethod', 'VerifyNativeExport.Run', '-logFile', "`"$testLog`"")
if (!$CaptureLayout) { $editorArguments += '-nographics' }
$process = Start-Process -FilePath $UnityEditor -ArgumentList $editorArguments -WindowStyle Hidden -PassThru
$process.WaitForExit()
if ($process.ExitCode -ne 0) { throw "Native export UI checks failed: $testLog" }
$result = Select-String -LiteralPath $testLog -Pattern 'Native export UI PASS:'
if (!$result) { throw "Native export UI checks did not finish: $testLog" }
Write-Output $result.Line
