#Requires -Version 7.0
param(
    [string]$Version='1.0.14',
    [string]$OutputRoot=('artifacts/online-build-'+[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()),
    [string]$BaseUrl='',
    [string]$ReuseComponents=''
)
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if($Version -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid version'}
if(-not $BaseUrl){$BaseUrl="https://github.com/wujianqin0000/inkstone-markdown/releases/download/v$Version"}
$base=[Uri]$BaseUrl
if(-not $base.IsAbsoluteUri -or ($base.Scheme -ne 'https' -and -not($base.Scheme -eq 'http' -and $base.IsLoopback)) -or $base.UserInfo -or $base.Fragment -or $base.Query){throw 'Use HTTPS component hosting (loopback HTTP is allowed for local QA)'}
$root=[IO.Path]::GetFullPath($OutputRoot,$PWD.Path)
$allowed=[IO.Path]::GetFullPath('artifacts',$PWD.Path)+'\'
if(-not $root.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $root)){throw 'Use a fresh project artifacts directory'}
$core=Join-Path $root 'core';$assets=Join-Path $root 'assets';$word=Join-Path $root 'word-content'
New-Item -ItemType Directory -Path $core,$assets,$word,(Join-Path $root 'empty-pandoc') -Force | Out-Null
$compressor=Join-Path $PWD 'tools/7zip/extra/x64/7za.exe'
$runtime=Join-Path $PWD 'artifacts/packaging/desktop-runtime.7z'
$decoder=Join-Path $PWD 'tools/7zip/7zr.exe'
$webview=Join-Path $PWD 'tools/downloads/MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
$pandoc=Join-Path $PWD 'tools/pandoc-optimized/pandoc.exe'
foreach($file in @($compressor,$runtime,$decoder,$webview,$pandoc)){if(-not(Test-Path -LiteralPath $file)){throw "Missing prepared build dependency: $file"}}
if((Get-AuthenticodeSignature -LiteralPath $webview).Status -ne 'Valid'){throw 'Microsoft WebView2 signature verification failed'}
function Sha([string]$file){(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()}
$runtimeHash=Sha $runtime;$decoderHash=Sha $decoder
$versionFile=Join-Path $root 'Version.cs'
('using System.Reflection; [assembly: AssemblyFileVersion("'+$Version+'.0")] namespace InkstoneSetup { internal static class BuildInfo { internal const string Version="'+$Version+'"; internal const string RuntimeVersion="10.0.9"; internal const string RuntimeSha256="'+$runtimeHash+'"; internal const string DecoderSha256="'+$decoderHash+'"; } }') | Set-Content -LiteralPath $versionFile -Encoding utf8NoBOM
& npm.cmd run build:web
if($LASTEXITCODE -ne 0){throw 'Web assets build failed'}
& node scripts/dotnet.mjs publish src/Inkstone/Inkstone.csproj --no-restore -r win-x64 --self-contained false -c Release -p:Version=$Version -p:RuntimeFrameworkVersion=10.0.9 -p:RollForward=LatestPatch -p:AppHostDotNetSearch=EnvironmentVariable "-p:PandocDirectory=$(Join-Path $root 'empty-pandoc')" -o $core
if($LASTEXITCODE -ne 0){throw 'Online core build failed'}
Move-Item -LiteralPath (Join-Path $core 'Inkstone.exe') -Destination (Join-Path $core 'Inkstone.App.exe')
& scripts/compile-launcher.ps1 -OutputRoot $core -VersionFile $versionFile
& scripts/compile-updater.ps1 -OutputRoot $core -VersionFile $versionFile
$compiler='C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$icon=Join-Path $PWD 'assets/brand/inkstone.ico';$manifest=Join-Path $PWD 'installer/app.manifest'
& $compiler /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu "/win32icon:$icon" "/win32manifest:$manifest" "/out:$(Join-Path $core 'Uninstall.exe')" /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $PWD 'installer/Uninstall.cs') (Join-Path $PWD 'installer/FileAssociations.cs')
if($LASTEXITCODE -ne 0){throw 'Online uninstaller compile failed'}
Copy-Item -LiteralPath $pandoc -Destination (Join-Path $word 'pandoc.exe')
foreach($license in (Get-ChildItem tools/pandoc-optimized -File | Where-Object Name -ne 'pandoc.exe' | Where-Object Name -ne 'receipt.json')){Copy-Item -LiteralPath $license.FullName -Destination (Join-Path $word $license.Name)}
$wordArchive=Join-Path $assets 'Inkstone-Component-Pandoc-3.14-x64.7z'
if($ReuseComponents){
    $prior=Get-Content -LiteralPath (Join-Path $ReuseComponents 'core/components.json') -Raw | ConvertFrom-Json
    $item=@($prior.components | Where-Object id -eq 'pandoc')[0];$candidate=Join-Path $ReuseComponents 'assets/Inkstone-Component-Pandoc-3.14-x64.7z'
    if($item.entrySha256 -ne (Sha $pandoc) -or (Sha $candidate) -ne $item.sha256){throw 'Cached Word component does not match current engine'}
    Copy-Item -LiteralPath $candidate -Destination $wordArchive
}else{
    & $compressor a $wordArchive (Join-Path $word '*') -t7z -m0=LZMA2 -mx=9 -md=64m -ms=on -mmt=2 -mtm=off -mta=off -mtc=off -bso0 -bsp0
    if($LASTEXITCODE -ne 0){throw 'Word component packing failed'}
}
$descriptors=@()
foreach($spec in @(
    @('decoder','26.06',$decoder,'Inkstone-Component-7zr-26.06-x64.exe'),
    @('desktop-runtime','10.0.9',$runtime,'Inkstone-Component-Desktop-10.0.9-x64.7z'),
    @('webview2',(Get-Item -LiteralPath $webview).VersionInfo.ProductVersion,$webview,'Inkstone-Component-WebView2-x64.exe')
)){
    $destination=Join-Path $assets $spec[3];Copy-Item -LiteralPath $spec[2] -Destination $destination
    $descriptors+=@{id=$spec[0];version=$spec[1];url=$BaseUrl.TrimEnd('/')+'/'+$spec[3];sha256=(Sha $destination);bytes=(Get-Item -LiteralPath $destination).Length}
}
$descriptors+=@{id='pandoc';version='3.14';url=$BaseUrl.TrimEnd('/')+'/'+(Split-Path -Leaf $wordArchive);sha256=(Sha $wordArchive);bytes=(Get-Item -LiteralPath $wordArchive).Length;entry='pandoc.exe';entrySha256=(Sha $pandoc);entryBytes=(Get-Item -LiteralPath $pandoc).Length}
$catalogue=@{schema=1;version=$Version;layout='on-demand';components=@($descriptors)}
$catalogue | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $core 'components.json') -Encoding utf8NoBOM
$fingerprint=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("INKSTONE-ON-DEMAND-1|$runtimeHash|$decoderHash|$(Sha $pandoc)"))).ToLowerInvariant()
& node scripts/prepare-update.mjs --catalogue --app $core --version $Version --runtime $fingerprint
if($LASTEXITCODE -ne 0){throw 'Online update catalogue failed'}
$coreArchive=Join-Path $assets "Inkstone-Core-$Version-x64.zip"
& $compressor a $coreArchive (Join-Path $core '*') -tzip -mx=9 -bso0 -bsp0
if($LASTEXITCODE -ne 0){throw 'Core packing failed'}
$bootstrapCatalogue=@{schema=1;version=$Version;layout='on-demand';components=@(@{id='core';version=$Version;url=$BaseUrl.TrimEnd('/')+'/'+(Split-Path -Leaf $coreArchive);sha256=(Sha $coreArchive);bytes=(Get-Item -LiteralPath $coreArchive).Length})}
$bootstrapManifest=Join-Path $root 'install-components.json'
$bootstrapCatalogue | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $bootstrapManifest -Encoding utf8NoBOM
$setup=Join-Path $assets "Inkstone-$Version-Setup-x64.exe"
& $compiler /nologo /nowarn:0649 /codepage:65001 /target:winexe /optimize+ /platform:anycpu "/win32icon:$icon" "/win32manifest:$manifest" "/out:$setup" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.CSharp.dll /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "/resource:$bootstrapManifest,online-components" "/resource:$(Join-Path $PWD 'assets/brand/inkstone-logo-256.png'),logo" (Join-Path $PWD 'installer/Setup.cs') (Join-Path $PWD 'installer/RuntimeSupport.cs') (Join-Path $PWD 'installer/OnDemandComponents.cs') (Join-Path $PWD 'installer/FileAssociations.cs') $versionFile
if($LASTEXITCODE -ne 0){throw 'Online setup compilation failed'}
$receipt=[ordered]@{version=$Version;mode='on-demand';root=$root;core=$core;assets=$assets;installer=$setup;installerBytes=(Get-Item -LiteralPath $setup).Length;installerSha256=(Sha $setup);coreBytes=(Get-Item -LiteralPath $coreArchive).Length;coreInstalledBytes=(Get-ChildItem -LiteralPath $core -Recurse -File | Measure-Object Length -Sum).Sum;runtimeFingerprint=$fingerprint;published=$false}
$receipt | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'build-receipt.json') -Encoding utf8NoBOM
$receipt | ConvertTo-Json
