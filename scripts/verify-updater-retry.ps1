#Requires -Version 7.0
param([string]$OutputRoot=('artifacts/updater-retry-'+[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()))
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$qaDirectory=[IO.Path]::GetFullPath($OutputRoot,$PWD.Path)
$artifacts=[IO.Path]::GetFullPath('artifacts',$PWD.Path)+[IO.Path]::DirectorySeparatorChar
if(-not $qaDirectory.StartsWith($artifacts,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $qaDirectory)){throw 'Use a fresh project artifacts directory'}
$version=(Get-Content -LiteralPath package.json | ConvertFrom-Json).version
$buildInfo=Get-Content -LiteralPath artifacts/packaging/Version.cs -Raw
if(-not $buildInfo.Contains('Version = "'+$version+'"')){throw 'Prepare build metadata for the current version first; do not bump the version for this test'}
New-Item -ItemType Directory -Path (Join-Path $qaDirectory 'bin') | Out-Null
& scripts/compile-updater.ps1 -OutputRoot (Join-Path $qaDirectory 'bin')
$compiler='C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /codepage:65001 /target:exe /optimize+ "/out:$(Join-Path $qaDirectory 'bin/RetryChecks.exe')" /r:System.Web.Extensions.dll (Join-Path $PWD 'installer\UpdateFiles.cs') (Join-Path $PWD 'tests\Updater.RetryChecks.cs')
if($LASTEXITCODE -ne 0){throw 'Retry check compilation failed'}
& $compiler /nologo /codepage:65001 /target:exe /optimize+ "/out:$(Join-Path $qaDirectory 'bin/LockFixture.exe')" (Join-Path $PWD 'tests\Updater.LockFixture.cs')
if($LASTEXITCODE -ne 0){throw 'Lock fixture compilation failed'}
& (Join-Path $qaDirectory 'bin/RetryChecks.exe') (Join-Path $qaDirectory 'file-operation-checks')
if($LASTEXITCODE -ne 0){throw 'Atomic retry checks failed'}
& node scripts/verify-incremental.mjs --updater (Join-Path $qaDirectory 'bin/Inkstone.Updater.exe') --retry-fixture (Join-Path $qaDirectory 'bin/LockFixture.exe')
if($LASTEXITCODE -ne 0){throw 'Incremental retry and recovery regression failed'}
$batch=Get-Content -LiteralPath artifacts/latest-incremental-checks.json | ConvertFrom-Json
@{status='passed';version=$version;published=$false;virtualMachineUsed=$false;fileChecks=(Join-Path $qaDirectory 'file-operation-checks/report.json');incrementalChecks=$batch;updater=(Join-Path $qaDirectory 'bin/Inkstone.Updater.exe')} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $qaDirectory 'report.json') -Encoding utf8NoBOM
Write-Output "Verified local updater retry: $qaDirectory"
