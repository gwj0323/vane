# 发布 Vane 并生成安装包和便携版 zip，输出到 dist\
# 需要 Inno Setup 6：winget install JRSoftware.InnoSetup
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version

$iscc = @(
    "$env:LocalAppData\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw '找不到 Inno Setup 6（ISCC.exe）' }

$publish = Join-Path $root 'publish\release'
$dist = Join-Path $root 'dist'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
New-Item -ItemType Directory -Force $dist | Out-Null

dotnet publish src\OpenGCC.App\OpenGCC.App.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -o $publish -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish 失败' }

& $iscc "/DAppVersion=$version" /Q installer\Vane.iss
if ($LASTEXITCODE -ne 0) { throw 'ISCC 失败' }

$zip = Join-Path $dist "Vane-$version-win-x64-portable.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$publish\*" -DestinationPath $zip

Get-ChildItem $dist | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
