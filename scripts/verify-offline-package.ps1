param([string]$Version='1.0.7')
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$setup=Join-Path $PWD "dist\墨阅Markdown-$Version-安装程序.exe"
$assembly=[Reflection.Assembly]::LoadFile($setup)
foreach($item in @(@('webview2','tools\downloads\MicrosoftEdgeWebView2RuntimeInstallerX64.exe'),@('decoder','tools\7zip\7zr.exe'),@('payload','artifacts\packaging\payload.7z'),@('desktopRuntime','artifacts\packaging\desktop-runtime.7z'))){
    $stream=$assembly.GetManifestResourceStream($item[0]);if($null -eq $stream){throw "Missing offline resource: $($item[0])"}
    $algorithm=[Security.Cryptography.SHA256]::Create()
    try {$actual=[Convert]::ToHexString($algorithm.ComputeHash($stream));$expected=(Get-FileHash -LiteralPath $item[1] -Algorithm SHA256).Hash;if($actual -ne $expected){throw "Resource integrity mismatch: $($item[0])"}}
    finally {$stream.Dispose();$algorithm.Dispose()}
    Write-Output "PASS offline resource integrity: $($item[0])"
}
& (Join-Path $PWD 'tools\7zip\7zr.exe') t artifacts/packaging/payload.7z -bso0 -bsp0
if($LASTEXITCODE -ne 0){throw 'Offline payload integrity check failed'}
& (Join-Path $PWD 'tools\7zip\7zr.exe') t artifacts/packaging/desktop-runtime.7z -bso0 -bsp0
if($LASTEXITCODE -ne 0){throw 'Complete offline .NET runtime integrity check failed'}
$receipt=Get-Content -LiteralPath dist/build-receipt.json | ConvertFrom-Json
if((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant() -ne $receipt.SHA256){throw 'Installer receipt mismatch'}
Write-Output 'PASS payload decoder compatibility and installer checksum'
@{status='passed';version=$Version;bytes=(Get-Item -LiteralPath $setup).Length;checks=@('full offline WebView2 retained byte-for-byte','embedded offline decoder retained byte-for-byte','embedded application payload retained byte-for-byte','complete untrimmed .NET desktop runtime retained byte-for-byte','application payload decoded and CRC verified','runtime payload decoded and CRC verified','installer SHA-256 matches receipt')} | ConvertTo-Json | Set-Content artifacts/offline-package-report.json -Encoding utf8NoBOM
