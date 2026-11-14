param([string]$UnityEditor = 'C:\Program Files\Unity\Hub\Editor\6000.3.25f1\Editor\Unity.exe')
$ErrorActionPreference = 'Stop'
$workspace = Split-Path $PSScriptRoot -Parent
$oneJsDirectory = Join-Path $workspace 'packages/OneJS'
$revision = '3e474adaf05395675377dbcf9045a788a43a7725'
if (!(Test-Path -LiteralPath "$oneJsDirectory/.git")) {
    & git clone --depth 1 --branch v2.3.5 https://github.com/Singtaa/OneJS.git $oneJsDirectory
    if ($LASTEXITCODE -ne 0) { throw 'OneJS download failed.' }
}
$actualRevision = & git -C $oneJsDirectory rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $actualRevision -ne $revision) { throw "Expected OneJS v2.3.5 ($revision), found $actualRevision. Use a separate clean packages/OneJS checkout." }
Push-Location (Join-Path $workspace 'web')
try {
    & bun install --frozen-lockfile
    if ($LASTEXITCODE -ne 0) { throw 'Overlay dependencies could not be installed.' }
    & bun run typecheck
    if ($LASTEXITCODE -ne 0) { throw 'Overlay type checking failed.' }
    & bun run build:onejs
    if ($LASTEXITCODE -ne 0) { throw 'Overlay bundle build failed.' }
} finally { Pop-Location }
$assetOutputs = @('windows-x64', 'linux-x64', 'macos') | ForEach-Object { Join-Path $PSScriptRoot "bin/Release/onejs/assets/$_/ui.bundle" }
$assetInputs = @("$PSScriptRoot/build-assets.ps1", "$PSScriptRoot/Editor/BuildOverlayAssets.cs", "$workspace/web/public/fonts/Orbit-Regular.ttf")
$editorVersion = (Get-Item -LiteralPath $UnityEditor).VersionInfo.ProductVersion.Split('_')[0].Split(' ')[0]
$signature = ((Get-FileHash -LiteralPath $assetInputs -Algorithm SHA256).Hash -join ':') + ':' + $editorVersion
$stampPath = Join-Path $PSScriptRoot 'bin/Release/onejs/assets/inputs.sha256'
$cachedSignature = if (Test-Path -LiteralPath $stampPath) { (Get-Content -LiteralPath $stampPath -Raw).Trim() } else { '' }
if ($signature -ne $cachedSignature -or @($assetOutputs | Where-Object { !(Test-Path -LiteralPath $_) }).Count -gt 0) {
    & "$PSScriptRoot/build-assets.ps1" -UnityEditor $UnityEditor
}
Write-Output "OneJS v2.3.5 source and overlay prepared."
