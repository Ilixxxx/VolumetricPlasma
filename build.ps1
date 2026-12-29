param(
    [string]$KspManagedDir = "C:\Program Files (x86)\Steam\steamapps\common\Kerbal Space Program\KSP_x64_Data\Managed",
    [string]$InstallGameData = ""
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path

Write-Host "=== [1/3] Compiling HLSL + ComputeShaders into Unity 2019.4.18f1 AssetBundle ===" -ForegroundColor Cyan
python -u "$Root\tools\build_bundle.py"
if ($LASTEXITCODE -ne 0) { throw "Shader bundle build failed" }

Write-Host "=== [2/3] Verifying AssetBundle Binary & Reflection ===" -ForegroundColor Cyan
python -u "$Root\tools\verify_bundle.py"
if ($LASTEXITCODE -ne 0) { throw "Shader bundle verification failed" }

Write-Host "=== [3/3] Building VolumetricPlasma.dll (.NET 4.7.2) ===" -ForegroundColor Cyan
dotnet build "$Root\src\VolumetricPlasma.csproj" -c Release "/p:KspManagedDir=$KspManagedDir"
if ($LASTEXITCODE -ne 0) { throw "C# plugin build failed" }

if ($InstallGameData -ne "") {
    $Dest = Join-Path $InstallGameData "VolumetricPlasma"
    Write-Host "=== Installing to $Dest ===" -ForegroundColor Green
    if (Test-Path $Dest) { Remove-Item -Recurse -Force $Dest }
    Copy-Item -Recurse -Force "$Root\GameData\VolumetricPlasma" $Dest
}

Write-Host "=== BUILD COMPLETE ===" -ForegroundColor Green
