param([string]$Version='1.0.4',[string]$Repository='wujianqin0000/inkstone-markdown',[string]$Notes='新增增量更新与自动重启、失败回滚；启动自动提示新版；优化运行库共享与 Word 组件体积；修复大文档编辑卡顿和双向滚动同步。',[string]$PreviousState='',[string]$ExampleSource='dist/导出示例')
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
$catalogue=Get-Content -LiteralPath artifacts/AppShared/.inkstone-update-state.json | ConvertFrom-Json
if($catalogue.version -ne $Version){throw 'Update catalogue version does not match installer'}
Copy-Item -LiteralPath artifacts/AppShared/.inkstone-update-state.json -Destination (Join-Path $folder 'update-files.json') -Force
$incremental=@();$incrementalAssets=@()
& node scripts/prepare-update.mjs --app artifacts/AppShared --version $Version --runtime $catalogue.runtimeFingerprint --out $folder
if($LASTEXITCODE -ne 0){throw 'Compatible incremental package generation failed'}
$delta=Get-Content -LiteralPath (Join-Path $folder 'incremental-receipt.json') | ConvertFrom-Json
$incrementalAssets+=Split-Path -Leaf $delta.file
$incremental+=@{fromVersion=$delta.fromVersion;downloadUrl="https://github.com/$Repository/releases/download/v$Version/$(Split-Path -Leaf $delta.file)";sha256=$delta.sha256;runtimeFingerprint=$delta.runtimeFingerprint;bytes=$delta.bytes}
if($PreviousState){
    & node scripts/prepare-update.mjs --app artifacts/AppShared --version $Version --runtime $catalogue.runtimeFingerprint --previous $PreviousState --out $folder
    if($LASTEXITCODE -ne 0){throw 'Version-specific incremental package generation failed'}
    $delta=Get-Content -LiteralPath (Join-Path $folder 'incremental-receipt.json') | ConvertFrom-Json
    $incrementalAssets+=Split-Path -Leaf $delta.file
    $incremental=@(@{fromVersion=$delta.fromVersion;downloadUrl="https://github.com/$Repository/releases/download/v$Version/$(Split-Path -Leaf $delta.file)";sha256=$delta.sha256;runtimeFingerprint=$delta.runtimeFingerprint;bytes=$delta.bytes})+$incremental
}
$manifest=[ordered]@{version=$Version;downloadUrl="https://github.com/$Repository/releases/download/v$Version/$name";sha256=$hash;notes=$Notes;incremental=@($incremental)}
$manifest|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $folder 'update.json') -Encoding utf8NoBOM
Copy-Item -LiteralPath 'docs\使用说明.txt' -Destination (Join-Path $folder 'QuickStart-zh-CN.txt') -Force
Copy-Item -LiteralPath 'assets\brand\inkstone-logo.png' -Destination (Join-Path $folder 'Inkstone-Logo.png') -Force
Copy-Item -LiteralPath 'assets\brand\inkstone.ico' -Destination (Join-Path $folder 'Inkstone-Icon.ico') -Force
$examples=Join-Path $folder "Inkstone-$Version-Export-Examples.zip"
if(Test-Path -LiteralPath $examples){Remove-Item -LiteralPath $examples}
$exampleStaging=Join-Path $folder 'example-content'
if(Test-Path -LiteralPath $exampleStaging){throw 'Use a fresh release example staging directory'}
New-Item -ItemType Directory -Path (Join-Path $exampleStaging 'images') -Force | Out-Null
foreach($file in @('document.html','document.pdf','document-landscape.pdf','document.docx')){Copy-Item -LiteralPath (Join-Path $ExampleSource $file) -Destination (Join-Path $exampleStaging $file)}
Copy-Item -LiteralPath samples/综合验收.md -Destination (Join-Path $exampleStaging '综合验收.md')
Copy-Item -LiteralPath samples/images/测试图片.png -Destination (Join-Path $exampleStaging 'images/测试图片.png')
Compress-Archive -Path (Join-Path $exampleStaging '*') -DestinationPath $examples
$assetNames=@($name,'update.json','update-files.json','QuickStart-zh-CN.txt',"Inkstone-$Version-Export-Examples.zip",'Inkstone-Logo.png','Inkstone-Icon.ico')+$incrementalAssets
$checksums=$assetNames | Sort-Object | ForEach-Object {((Get-FileHash -LiteralPath (Join-Path $folder $_) -Algorithm SHA256).Hash.ToLowerInvariant())+'  '+$_}
$checksums|Set-Content -LiteralPath (Join-Path $folder 'SHA256SUMS.txt') -Encoding utf8NoBOM
Write-Output "Release assets prepared in $folder"
