param([string]$Version='1.0.2',[string]$Repository='wujianqin0000/inkstone-markdown')
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if($Version -notmatch '^\d+\.\d+\.\d+$' -or $Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$'){throw 'Invalid version or repository'}
$source=Join-Path $PWD "dist\墨阅Markdown-$Version-安装程序.exe"
if(-not(Test-Path -LiteralPath $source)){throw "Installer not found: $source"}
$actualVersion=(Get-Item -LiteralPath $source).VersionInfo.FileVersion
if($actualVersion -ne "$Version.0"){throw "Installer version mismatch: $actualVersion"}
$folder=Join-Path $PWD "artifacts\release\v$Version"
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$name="Inkstone-$Version-Setup-x64.exe"
Copy-Item -LiteralPath $source -Destination (Join-Path $folder $name) -Force
$hash=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest=[ordered]@{version=$Version;downloadUrl="https://github.com/$Repository/releases/download/v$Version/$name";sha256=$hash;notes='Windows 本地 Markdown 编辑、实时预览及 HTML/PDF/Word 导出；内置官方 GitHub 更新源，升级保留文档与设置。'}
$manifest|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $folder 'update.json') -Encoding utf8NoBOM
Copy-Item -LiteralPath 'docs\使用说明.txt' -Destination (Join-Path $folder 'QuickStart-zh-CN.txt') -Force
$examples=Join-Path $folder "Inkstone-$Version-Export-Examples.zip"
if(Test-Path -LiteralPath $examples){Remove-Item -LiteralPath $examples}
Compress-Archive -Path 'dist\导出示例\*' -DestinationPath $examples
$checksums=Get-ChildItem -LiteralPath $folder -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name | ForEach-Object {((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())+'  '+$_.Name}
$checksums|Set-Content -LiteralPath (Join-Path $folder 'SHA256SUMS.txt') -Encoding utf8NoBOM
Write-Output "Release assets prepared in $folder"
