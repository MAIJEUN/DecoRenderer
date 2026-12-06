# DecoRenderer 셰이더 번들 빌드: unity/decorenderer.bundle 을 만든다.
# 사용: powershell -File unity/build.ps1  (Unity 6000.3.25f1 필요. 다른 위치면 -Editor 로 준다)
param([string]$Editor = 'D:\Unity\Editor\6000.3.25f1\Editor\Unity.exe')
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $root 'out/unity-build'
if (!(Test-Path $Editor)) { throw "Unity editor not found: $Editor" }
New-Item -ItemType Directory -Force "$project/Assets/Shaders", "$project/Assets/Editor", "$project/Packages", "$project/ProjectSettings" | Out-Null
Copy-Item -Force "$PSScriptRoot/Shaders/*" "$project/Assets/Shaders/"
Copy-Item -Force "$PSScriptRoot/Editor/Build.cs" "$project/Assets/Editor/Build.cs"
Set-Content -LiteralPath "$project/Packages/manifest.json" -Encoding utf8 -Value '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0"}}'
Set-Content -LiteralPath "$project/ProjectSettings/ProjectVersion.txt" -Encoding utf8 -Value 'm_EditorVersion: 6000.3.25f1'
$log = "$project/editor-build.log"
$p = Start-Process -FilePath $Editor -ArgumentList @('-batchmode', '-quit', '-nographics', '-noUpm', '-projectPath', $project, '-executeMethod', 'DecoRendererBuild.Run', '-logFile', $log) -PassThru -WindowStyle Hidden
if (!$p.WaitForExit(600000)) { $p.Kill(); throw "Unity batch build timed out. See $log" }
if ($p.ExitCode -ne 0) { throw "Unity bundle build failed ($($p.ExitCode)). See $log" }
Copy-Item -Force "$project/bundle/decorenderer.bundle" "$PSScriptRoot/decorenderer.bundle"
Get-FileHash -Algorithm SHA256 "$PSScriptRoot/decorenderer.bundle"
