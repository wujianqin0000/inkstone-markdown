param([string]$Version='1.0.3',[string]$Repository='wujianqin0000/inkstone-markdown',[string]$Notes='默认以阅读模式打开文档，点击编辑或按 F2 切换；新增墨阅书页 Logo，切换保留未保存内容和撤销记录。')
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
$manifest=[ordered]@{version=$Version;downloadUrl="https://github.com/$Repository/releases/download/v$Version/$name";sha256=$hash;notes=$Notes}
$manifest|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $folder 'update.json') -Encoding utf8NoBOM
Copy-Item -LiteralPath 'docs\使用说明.txt' -Destination (Join-Path $folder 'QuickStart-zh-CN.txt') -Force
Copy-Item -LiteralPath 'assets\brand\inkstone-logo.png' -Destination (Join-Path $folder 'Inkstone-Logo.png') -Force
Copy-Item -LiteralPath 'assets\brand\inkstone.ico' -Destination (Join-Path $folder 'Inkstone-Icon.ico') -Force
$examples=Join-Path $folder "Inkstone-$Version-Export-Examples.zip"
if(Test-Path -LiteralPath $examples){Remove-Item -LiteralPath $examples}
Compress-Archive -Path 'dist\导出示例\*' -DestinationPath $examples
$assetNames=@($name,'update.json','QuickStart-zh-CN.txt',"Inkstone-$Version-Export-Examples.zip",'Inkstone-Logo.png','Inkstone-Icon.ico')
$checksums=$assetNames | Sort-Object | ForEach-Object {((Get-FileHash -LiteralPath (Join-Path $folder $_) -Algorithm SHA256).Hash.ToLowerInvariant())+'  '+$_}
$checksums|Set-Content -LiteralPath (Join-Path $folder 'SHA256SUMS.txt') -Encoding utf8NoBOM
Write-Output "Release assets prepared in $folder"
