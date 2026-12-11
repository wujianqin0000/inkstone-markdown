#Requires -Version 7.0
param([string]$OutputRoot=('artifacts/association-preference-'+[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()))
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$taskRoot=[IO.Path]::GetFullPath($PWD.Path);$taskOutput=[IO.Path]::GetFullPath($OutputRoot,$taskRoot)
if(-not $taskOutput.StartsWith((Join-Path $taskRoot 'artifacts')+'\',[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $taskOutput)){throw 'Use a fresh project artifacts directory'}
New-Item -ItemType Directory -Path $taskOutput -Force | Out-Null
$taskBefore=[long]((Get-ChildItem -LiteralPath $taskRoot -File -Force -Recurse | Measure-Object Length -Sum).Sum)
$taskVersion=(Get-Content package.json -Raw|ConvertFrom-Json).version
$taskInfo=Join-Path $taskOutput 'Version.cs'
('namespace InkstoneSetup { internal static class BuildInfo { internal const string Version="'+$taskVersion+'",RuntimeVersion="10.0.9",RuntimeSha256="'+('0'*64)+'",DecoderSha256="'+('0'*64)+'"; } }')|Set-Content -LiteralPath $taskInfo -Encoding utf8NoBOM
$taskCompiler='C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe';$taskHarness=Join-Path $taskOutput 'AssociationPreferenceChecks.exe'
& $taskCompiler /nologo /target:exe /main:AssociationPreferenceChecks /codepage:65001 "/out:$taskHarness" /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.CSharp.dll /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll (Join-Path $taskRoot 'tests/AssociationPreference.Checks.cs') (Join-Path $taskRoot 'installer/Setup.cs') (Join-Path $taskRoot 'installer/FileAssociations.cs') (Join-Path $taskRoot 'installer/RuntimeSupport.cs') (Join-Path $taskRoot 'installer/OnDemandComponents.cs') $taskInfo
if($LASTEXITCODE){throw 'Association harness compile failed'}
& $taskHarness $taskOutput
if($LASTEXITCODE){throw 'Association checks failed'}
# The native uninstaller links the same restoration implementation.
& $taskCompiler /nologo /target:winexe /codepage:65001 "/out:$taskOutput\Uninstall.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $taskRoot 'installer/Uninstall.cs') (Join-Path $taskRoot 'installer/FileAssociations.cs')
if($LASTEXITCODE){throw 'Uninstaller compile failed'}
# Only the disposable compiled fixtures are removed; retain the source and small report.
foreach($taskName in @('AssociationPreferenceChecks.exe','AssociationProbe.dll','Uninstall.exe','Version.cs','中文 程序/Inkstone.exe')){
    $taskFile=[IO.Path]::GetFullPath((Join-Path $taskOutput $taskName))
    if(-not $taskFile.StartsWith($taskOutput+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe test cleanup path'}
    if(Test-Path -LiteralPath $taskFile){Remove-Item -LiteralPath $taskFile -Force}
}
$taskDirectory=Join-Path $taskOutput '中文 程序';if((Test-Path -LiteralPath $taskDirectory) -and @(Get-ChildItem -LiteralPath $taskDirectory -Force).Count -eq 0){Remove-Item -LiteralPath $taskDirectory}
$taskAfter=[long]((Get-ChildItem -LiteralPath $taskRoot -File -Force -Recurse | Measure-Object Length -Sum).Sum)
@{status='passed';beforeBytes=$taskBefore;afterBytes=$taskAfter;retained='small association test report only';temporaryBinariesRemoved=$true;version=$taskVersion;published=$false}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $taskOutput 'cleanup-report.json') -Encoding utf8NoBOM
@{status='passed';root=$taskOutput;report=(Join-Path $taskOutput 'report.json')}|ConvertTo-Json|Set-Content -LiteralPath artifacts/latest-association-preference.json -Encoding utf8NoBOM
