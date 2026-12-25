param([string]$Version = '1.0.16', [switch]$SkipPublish, [switch]$Online, [string]$OnlineOutputRoot='')
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Version must be major.minor.patch' }
if($Online){
    if($SkipPublish){throw 'Online builds require rebuilding the core'}
    $options=@{Version=$Version};if($OnlineOutputRoot){$options.OutputRoot=$OnlineOutputRoot}
    & $PSScriptRoot\package-online.ps1 @options
    return
}
New-Item -ItemType Directory -Path 'dist','artifacts\packaging','artifacts\AppShared' -Force | Out-Null
& $PSScriptRoot\build-brand-assets.ps1
& node scripts/fetch-7zip.mjs
if ($LASTEXITCODE -ne 0) { throw '7-Zip tool verification failed' }
& node scripts/fetch-llvm.mjs
if ($LASTEXITCODE -ne 0) { throw 'LLVM tool verification failed' }
& node scripts/optimize-pandoc.mjs
if ($LASTEXITCODE -ne 0) { throw 'Pandoc optimization failed' }
$compressor=Join-Path $PWD 'tools\7zip\extra\x64\7za.exe'
if (-not $SkipPublish) {
    $appOutput=Join-Path $PWD 'artifacts\AppShared'
    if(Test-Path -LiteralPath $appOutput){
        $item=Get-Item -LiteralPath $appOutput
        if($item.FullName -ne $appOutput -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unsafe build output path'}
        Remove-Item -LiteralPath $appOutput -Recurse -Force
    }
    & npm.cmd run build:web
    if ($LASTEXITCODE -ne 0) { throw 'Web build failed' }
    & node scripts/generate-licenses.mjs
    & node scripts/prepare-shared-runtime.mjs
    if ($LASTEXITCODE -ne 0) { throw 'Complete desktop runtime preparation failed' }
    & node scripts/dotnet.mjs publish src/Inkstone/Inkstone.csproj --no-restore -r win-x64 --self-contained false -c Release -p:Version=$Version -p:RuntimeFrameworkVersion=10.0.9 -p:RollForward=LatestPatch -p:AppHostDotNetSearch=EnvironmentVariable "-p:PandocDirectory=$(Join-Path $PWD 'tools\pandoc-optimized')" -o artifacts/AppShared
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
    Move-Item -LiteralPath 'artifacts\AppShared\Inkstone.exe' -Destination 'artifacts\AppShared\Inkstone.App.exe' -Force
}
$runtimeArchive=Join-Path $PWD 'artifacts\packaging\desktop-runtime.7z'
if(Test-Path -LiteralPath $runtimeArchive){Remove-Item -LiteralPath $runtimeArchive}
& $compressor a $runtimeArchive (Join-Path $PWD 'artifacts\SharedRuntime\*') -t7z -m0=LZMA2 -mx=9 -md=64m -ms=on -mmt=2 -mtm=off -mta=off -mtc=off -bso0 -bsp0
if($LASTEXITCODE -ne 0){throw 'Runtime archive compression failed'}
$runtimeHash=(Get-FileHash -LiteralPath $runtimeArchive -Algorithm SHA256).Hash.ToLowerInvariant()
$decoderHash=(Get-FileHash -LiteralPath 'tools\7zip\7zr.exe' -Algorithm SHA256).Hash.ToLowerInvariant()
$versionCode = 'using System.Reflection; [assembly: AssemblyFileVersion("' + $Version + '.0")] namespace InkstoneSetup { internal static class BuildInfo { internal const string Version = "' + $Version + '"; internal const string RuntimeVersion="10.0.9"; internal const string RuntimeSha256="'+$runtimeHash+'"; internal const string DecoderSha256="'+$decoderHash+'"; } }'
Set-Content -LiteralPath 'artifacts\packaging\Version.cs' -Value $versionCode -Encoding UTF8
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$brandIcon=Join-Path $PWD 'assets\brand\inkstone.ico'
$winManifest=Join-Path $PWD 'installer\app.manifest'
& $PSScriptRoot\compile-launcher.ps1
& $PSScriptRoot\compile-updater.ps1
& $compiler /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu "/win32icon:$brandIcon" "/win32manifest:$winManifest" "/out:$(Join-Path $PWD 'artifacts\AppShared\Uninstall.exe')" /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $PWD 'installer\Uninstall.cs') (Join-Path $PWD 'installer\FileAssociations.cs')
if ($LASTEXITCODE -ne 0) { throw 'Uninstaller compile failed' }
$pandocHash=(Get-FileHash -LiteralPath artifacts/AppShared/Tools/pandoc/pandoc.exe -Algorithm SHA256).Hash.ToLowerInvariant()
$runtimeFingerprint=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("INKSTONE-RUNTIME-1|10.0.9|$runtimeHash|$decoderHash|$pandocHash"))).ToLowerInvariant()
& node scripts/prepare-update.mjs --catalogue --app artifacts/AppShared --version $Version --runtime $runtimeFingerprint
if ($LASTEXITCODE -ne 0) { throw 'Update catalogue generation failed' }
$payload = Join-Path $PWD 'artifacts\packaging\payload.7z'
if (Test-Path -LiteralPath $payload) { Remove-Item -LiteralPath $payload }
& $compressor a $payload (Join-Path $PWD 'artifacts\AppShared\*') -t7z -m0=LZMA2 -mx=9 -md=64m -ms=on -mmt=2 -bso0 -bsp0
if ($LASTEXITCODE -ne 0) { throw 'Offline payload compression failed' }
& $PSScriptRoot\compile-installer.ps1 -Version $Version
