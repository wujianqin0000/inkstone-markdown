param([string]$Version = '1.0.12')
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$env:npm_config_cache=Join-Path $PWD '.cache\npm'
& npm.cmd ci --no-audit --no-fund
if($LASTEXITCODE -ne 0){throw 'npm ci failed'}
& node scripts/fetch-tools.mjs
if($LASTEXITCODE -ne 0){throw 'Pandoc download failed'}
New-Item -ItemType Directory -Path 'tools\pandoc' -Force | Out-Null
Expand-Archive -LiteralPath 'tools\downloads\pandoc-3.14-windows-x86_64.zip' -DestinationPath 'tools\downloads\pandoc-extracted' -Force
Get-ChildItem -LiteralPath 'tools\downloads\pandoc-extracted' -Recurse -Filter pandoc.exe | ForEach-Object {Copy-Item -LiteralPath $_.FullName -Destination 'tools\pandoc\pandoc.exe'}
Get-ChildItem -LiteralPath 'tools\downloads\pandoc-extracted' -Recurse -Filter COPYRIGHT* | ForEach-Object {Copy-Item -LiteralPath $_.FullName -Destination 'tools\pandoc\COPYRIGHT.txt'}
& node scripts/fetch-nuget.mjs
if($LASTEXITCODE -ne 0){throw 'NuGet package download failed'}
& node scripts/dotnet.mjs restore src/Inkstone/Inkstone.csproj --configfile NuGet.Config --source tools/nuget -r win-x64
if($LASTEXITCODE -ne 0){throw 'Restore failed'}
& node scripts/fetch-webview.mjs
if($LASTEXITCODE -ne 0){throw 'WebView2 download failed'}
& $PSScriptRoot\package.ps1 -Version $Version
if($LASTEXITCODE -ne 0){throw 'Package failed'}
