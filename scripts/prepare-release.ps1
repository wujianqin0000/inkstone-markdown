param([string]$Version='1.0.12',[string]$Repository='wujianqin0000/inkstone-markdown',[string]$Notes='新增免费网页分享，无需登录。选择 1 天、3 天或 7 天，生成 HTML 链接并自动复制。仅确认分享后上传正文和图片，请勿分享敏感内容。保留旧版分享文档的本地转存功能。',[string]$PreviousState='',[string]$ExampleSource='dist/导出示例',[string]$OnlineBuild='')
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if($Version -notmatch '^\d+\.\d+\.\d+$' -or $Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$'){throw 'Invalid version or repository'}
$source=Join-Path $PWD "dist\墨阅Markdown-$Version-安装程序.exe"
$appRoot=Join-Path $PWD 'artifacts/AppShared';$componentAssets=@()
if($OnlineBuild){
    $online=Get-Content -LiteralPath (Join-Path $OnlineBuild 'build-receipt.json') -Raw | ConvertFrom-Json
    if($online.version -ne $Version -or $online.mode -ne 'on-demand'){throw 'Online build version mismatch'}
    $source=$online.installer;$appRoot=$online.core
    if((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant() -ne $online.installerSha256){throw 'Online installer hash mismatch'}
    $components=Get-Content -LiteralPath (Join-Path $appRoot 'components.json') -Raw | ConvertFrom-Json
    $bootstrap=Get-Content -LiteralPath (Join-Path $OnlineBuild 'install-components.json') -Raw | ConvertFrom-Json
    foreach($component in @($components.components)+@($bootstrap.components)){
        $uri=[Uri]$component.url;$expected="https://github.com/$Repository/releases/download/v$Version/"
        $assetName=[IO.Path]::GetFileName($uri.AbsolutePath)
        if($component.url -ne $expected+[Uri]::EscapeDataString($assetName) -or $uri.Query -or $uri.Fragment -or $uri.UserInfo){throw 'Rebuild using the official HTTPS release asset base before publishing (QA URLs cannot be published)'}
        $file=Join-Path $online.assets ([IO.Path]::GetFileName($uri.AbsolutePath))
        if((Get-Item -LiteralPath $file).Length -ne $component.bytes -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -ne $component.sha256){throw 'Component release asset mismatch'}
        $componentAssets+=$file
    }
}
if(-not(Test-Path -LiteralPath $source)){throw "Installer not found: $source"}
$actualVersion=(Get-Item -LiteralPath $source).VersionInfo.FileVersion
if($actualVersion -ne "$Version.0"){throw "Installer version mismatch: $actualVersion"}
$folder=Join-Path $PWD "artifacts\release\v$Version"
if(Test-Path -LiteralPath $folder){throw 'Use a fresh release staging directory; existing release assets will not be overwritten'}
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$name="Inkstone-$Version-Setup-x64.exe"
Copy-Item -LiteralPath $source -Destination (Join-Path $folder $name) -Force
$hash=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
$catalogue=Get-Content -LiteralPath (Join-Path $appRoot '.inkstone-update-state.json') | ConvertFrom-Json
if($catalogue.version -ne $Version){throw 'Update catalogue version does not match installer'}
Copy-Item -LiteralPath (Join-Path $appRoot '.inkstone-update-state.json') -Destination (Join-Path $folder 'update-files.json') -Force
foreach($asset in $componentAssets){Copy-Item -LiteralPath $asset -Destination (Join-Path $folder (Split-Path -Leaf $asset)) -Force}
$incremental=@();$incrementalAssets=@()
& node scripts/prepare-update.mjs --app $appRoot --version $Version --runtime $catalogue.runtimeFingerprint --out $folder
if($LASTEXITCODE -ne 0){throw 'Compatible incremental package generation failed'}
$delta=Get-Content -LiteralPath (Join-Path $folder 'incremental-receipt.json') | ConvertFrom-Json
$incrementalAssets+=Split-Path -Leaf $delta.file
$incremental+=@{fromVersion=$delta.fromVersion;downloadUrl="https://github.com/$Repository/releases/download/v$Version/$(Split-Path -Leaf $delta.file)";sha256=$delta.sha256;runtimeFingerprint=$delta.runtimeFingerprint;bytes=$delta.bytes}
if($PreviousState){
    $previous=Get-Content -LiteralPath $PreviousState -Raw | ConvertFrom-Json
    if($previous.runtimeFingerprint -eq $catalogue.runtimeFingerprint){
    & node scripts/prepare-update.mjs --app $appRoot --version $Version --runtime $catalogue.runtimeFingerprint --previous $PreviousState --out $folder
    if($LASTEXITCODE -ne 0){throw 'Version-specific incremental package generation failed'}
    $delta=Get-Content -LiteralPath (Join-Path $folder 'incremental-receipt.json') | ConvertFrom-Json
    $incrementalAssets+=Split-Path -Leaf $delta.file
    $incremental=@(@{fromVersion=$delta.fromVersion;downloadUrl="https://github.com/$Repository/releases/download/v$Version/$(Split-Path -Leaf $delta.file)";sha256=$delta.sha256;runtimeFingerprint=$delta.runtimeFingerprint;bytes=$delta.bytes})+$incremental
    }else{Write-Output 'Previous deployment layout differs; old clients will use the full installer transition.'}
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
$assetNames=@($name,'update.json','update-files.json','QuickStart-zh-CN.txt',"Inkstone-$Version-Export-Examples.zip",'Inkstone-Logo.png','Inkstone-Icon.ico')+$incrementalAssets+@($componentAssets | ForEach-Object {Split-Path -Leaf $_})
$checksums=$assetNames | Sort-Object | ForEach-Object {((Get-FileHash -LiteralPath (Join-Path $folder $_) -Algorithm SHA256).Hash.ToLowerInvariant())+'  '+$_}
$checksums|Set-Content -LiteralPath (Join-Path $folder 'SHA256SUMS.txt') -Encoding utf8NoBOM
Write-Output "Release assets prepared in $folder"
