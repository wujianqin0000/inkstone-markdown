param([string]$OutputRoot='artifacts/AppShared',[string]$VersionFile='artifacts/packaging/Version.cs')
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$outputPath=[IO.Path]::GetFullPath($OutputRoot,$PWD.Path)
$versionPath=[IO.Path]::GetFullPath($VersionFile,$PWD.Path)
$compiler='C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu "/win32icon:$(Join-Path $PWD 'assets\brand\inkstone.ico')" "/win32manifest:$(Join-Path $PWD 'installer\app.manifest')" "/out:$(Join-Path $outputPath 'Inkstone.exe')" /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Windows.Forms.dll /r:System.Core.dll /r:System.Web.Extensions.dll (Join-Path $PWD 'installer\Launcher.cs') (Join-Path $PWD 'installer\UpdateGate.cs') (Join-Path $PWD 'installer\OnDemandComponents.cs') (Join-Path $PWD 'installer\OnDemandPreparation.cs') (Join-Path $PWD 'installer\RuntimeSupport.cs') $versionPath
if($LASTEXITCODE -ne 0){throw 'Runtime-aware launcher compile failed'}
