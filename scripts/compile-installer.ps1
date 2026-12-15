param([string]$Version='1.0.11')
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if($Version -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid version'}
$payload=Join-Path $PWD 'artifacts\packaging\payload.7z'
$runtimeArchive=Join-Path $PWD 'artifacts\packaging\desktop-runtime.7z'
$runtime=Join-Path $PWD 'tools\downloads\MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
$runtimeHash=(Get-FileHash -LiteralPath $runtimeArchive -Algorithm SHA256).Hash.ToLowerInvariant()
$decoderHash=(Get-FileHash -LiteralPath tools/7zip/7zr.exe -Algorithm SHA256).Hash.ToLowerInvariant()
$buildInfo=Get-Content artifacts/packaging/Version.cs -Raw
if(-not $buildInfo.Contains('Version = "'+$Version+'"') -or -not $buildInfo.Contains($runtimeHash) -or -not $buildInfo.Contains($decoderHash)){throw 'Build info and offline archive do not match; run package.ps1'}
$signature=Get-AuthenticodeSignature -LiteralPath $runtime
if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Microsoft Corporation'){throw 'WebView2 signature invalid'}
$setup=Join-Path $PWD "dist\墨阅Markdown-$Version-安装程序.exe"
$compiler='C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu "/win32icon:$(Join-Path $PWD 'assets\brand\inkstone.ico')" "/win32manifest:$(Join-Path $PWD 'installer\app.manifest')" "/out:$setup" /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.CSharp.dll "/resource:$payload,payload" "/resource:$runtime,webview2" "/resource:$runtimeArchive,desktopRuntime" "/resource:$(Join-Path $PWD 'tools\7zip\7zr.exe'),decoder" "/resource:$(Join-Path $PWD 'assets\brand\inkstone-logo-256.png'),logo" (Join-Path $PWD 'installer\Setup.cs') (Join-Path $PWD 'installer\FileAssociations.cs') (Join-Path $PWD 'installer\OnDemandComponents.cs') (Join-Path $PWD 'installer\RuntimeSupport.cs') (Join-Path $PWD 'artifacts\packaging\Version.cs')
if($LASTEXITCODE -ne 0){throw 'Installer compile failed'}
$hash=(Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
@{Version=$Version;File=$setup;Bytes=(Get-Item -LiteralPath $setup).Length;SHA256=$hash;Runtime='shared with complete offline fallback';Pandoc='3.14, debug symbols stripped'} | ConvertTo-Json | Set-Content dist/build-receipt.json -Encoding utf8
@{version=$Version;downloadUrl='https://YOUR-UPDATE-HOST/InkstoneSetup.exe';sha256=$hash;notes='请填写此版本更新说明。'}|ConvertTo-Json|Set-Content dist/update-manifest.example.json -Encoding utf8
Copy-Item -LiteralPath docs/使用说明.txt -Destination dist/使用说明.txt -Force
Write-Output "Built $setup"
Write-Output "SHA256 $hash"
