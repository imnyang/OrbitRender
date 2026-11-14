param([string]$UnityEditor = 'C:\Program Files\Unity\Hub\Editor\6000.3.25f1\Editor\Unity.exe')
$ErrorActionPreference = 'Stop'
$sourceRoot = Split-Path $PSScriptRoot -Parent
$editorVersion = (Get-Item -LiteralPath $UnityEditor).VersionInfo.ProductVersion.Split('_')[0].Split(' ')[0]
$assetProject = Join-Path $sourceRoot "packages/OneJSAssets-$editorVersion"
New-Item -ItemType Directory -Force -Path "$assetProject/Assets/Editor", "$assetProject/Packages", "$assetProject/ProjectSettings" | Out-Null
Set-Content -LiteralPath "$assetProject/Packages/manifest.json" -Value '{"dependencies":{"com.unity.modules.uielements":"1.0.0","com.unity.modules.assetbundle":"1.0.0","com.unity.modules.imageconversion":"1.0.0"}}'
Set-Content -LiteralPath "$assetProject/ProjectSettings/ProjectVersion.txt" -Value "m_EditorVersion: $editorVersion"
Copy-Item -LiteralPath "$PSScriptRoot/Editor/BuildOverlayAssets.cs" -Destination "$assetProject/Assets/Editor/BuildOverlayAssets.cs" -Force
Copy-Item -LiteralPath "$sourceRoot/web/public/fonts/Orbit-Regular.ttf" -Destination "$assetProject/Assets/Orbit-Regular.ttf" -Force
Set-Content -LiteralPath "$assetProject/Assets/Default.tss" -Value '@import url("unity-theme://default");'
$env:ORBIT_OVERLAY_ASSET_OUTPUT = Join-Path $PSScriptRoot 'bin/Release/onejs/assets'
$assetLog = Join-Path $assetProject 'build.log'
$editorProcess = Start-Process -FilePath $UnityEditor -ArgumentList @('-batchmode', '-nographics', '-quit', '-projectPath', "`"$assetProject`"", '-executeMethod', 'BuildOverlayAssets.Build', '-logFile', "`"$assetLog`"") -WindowStyle Hidden -PassThru
Write-Output "Unity asset build PID: $($editorProcess.Id); log: $assetLog"
$editorProcess.WaitForExit()
if ($editorProcess.ExitCode -ne 0) { throw "Unity UI asset build failed. See $assetLog" }
foreach ($platformName in @('windows-x64', 'linux-x64', 'macos')) {
    if (!(Test-Path -LiteralPath "$env:ORBIT_OVERLAY_ASSET_OUTPUT/$platformName/ui.bundle")) { throw "Missing UI bundle: $platformName" }
}
$assetInputs = @("$PSScriptRoot/build-assets.ps1", "$PSScriptRoot/Editor/BuildOverlayAssets.cs", "$sourceRoot/web/public/fonts/Orbit-Regular.ttf")
$signature = ((Get-FileHash -LiteralPath $assetInputs -Algorithm SHA256).Hash -join ':') + ':' + $editorVersion
Set-Content -LiteralPath "$env:ORBIT_OVERLAY_ASSET_OUTPUT/inputs.sha256" -Value $signature
