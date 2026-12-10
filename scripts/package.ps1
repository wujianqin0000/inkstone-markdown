param([string]$Version = '1.0.3', [switch]$SkipPublish)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Version must be major.minor.patch' }
New-Item -ItemType Directory -Path 'dist','artifacts\packaging' -Force | Out-Null
& $PSScriptRoot\build-brand-assets.ps1
if (-not $SkipPublish) {
    & npm.cmd run build:web
    if ($LASTEXITCODE -ne 0) { throw 'Web build failed' }
    & node scripts/generate-licenses.mjs
    & node scripts/dotnet.mjs publish src/Inkstone/Inkstone.csproj --no-restore -r win-x64 --self-contained true -c Release -p:Version=$Version -o artifacts/App
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
}
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework C# compiler not found' }
& $compiler /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu "/win32icon:$(Join-Path $PWD 'assets\brand\inkstone.ico')" "/win32manifest:$(Join-Path $PWD 'installer\app.manifest')" "/out:$(Join-Path $PWD 'artifacts\App\Uninstall.exe')" /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $PWD 'installer\Uninstall.cs')
if ($LASTEXITCODE -ne 0) { throw 'Uninstaller compile failed' }
$versionCode = 'using System.Reflection; [assembly: AssemblyFileVersion("' + $Version + '.0")] namespace InkstoneSetup { internal static class BuildInfo { internal const string Version = "' + $Version + '"; } }'
Set-Content -LiteralPath 'artifacts\packaging\Version.cs' -Value $versionCode -Encoding UTF8
Add-Type -AssemblyName System.IO.Compression.FileSystem
$payload = Join-Path $PWD 'artifacts\packaging\payload.zip'
if (Test-Path -LiteralPath $payload) { Remove-Item -LiteralPath $payload }
[System.IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $PWD 'artifacts\App'), $payload, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$runtime = Join-Path $PWD 'tools\downloads\MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
$signature = Get-AuthenticodeSignature -LiteralPath $runtime
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Microsoft Corporation') { throw 'WebView2 installer signature invalid' }
$setup = Join-Path $PWD ('dist\墨阅Markdown-' + $Version + '-安装程序.exe')
& $compiler /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu "/win32icon:$(Join-Path $PWD 'assets\brand\inkstone.ico')" "/win32manifest:$(Join-Path $PWD 'installer\app.manifest')" "/out:$setup" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:Microsoft.CSharp.dll "/resource:$payload,payload" "/resource:$runtime,webview2" "/resource:$(Join-Path $PWD 'assets\brand\inkstone-logo-256.png'),logo" (Join-Path $PWD 'installer\Setup.cs') (Join-Path $PWD 'artifacts\packaging\Version.cs')
if ($LASTEXITCODE -ne 0) { throw 'Installer compile failed' }
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = [ordered]@{version=$Version;downloadUrl='https://YOUR-UPDATE-HOST/InkstoneSetup.exe';sha256=$hash;notes='请填写此版本更新说明。'}
$manifest | ConvertTo-Json | Set-Content -LiteralPath 'dist\update-manifest.example.json' -Encoding utf8
@{Version=$Version;File=$setup;Bytes=(Get-Item -LiteralPath $setup).Length;SHA256=$hash} | ConvertTo-Json | Set-Content -LiteralPath 'dist\build-receipt.json' -Encoding utf8
Write-Output "Built $setup"
Write-Output "SHA256 $hash"
Copy-Item -LiteralPath 'docs\使用说明.txt' -Destination 'dist\使用说明.txt' -Force
