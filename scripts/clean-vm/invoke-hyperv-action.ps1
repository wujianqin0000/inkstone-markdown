param([Parameter(Mandatory=$true)][string]$Action,[string]$Key='Enter',[switch]$Wait)
$ErrorActionPreference='Stop'
$script=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'hyperv-action.ps1'))
$arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+$script+'"'),'-Action',$Action)
if($Action -eq 'GuestKey'){$arguments+=@('-Key',$Key)}
$started=[DateTimeOffset]::Now
$child=Start-Process -FilePath (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') -ArgumentList $arguments -Verb RunAs -WindowStyle Hidden -PassThru
if(-not $Wait){Write-Output ($Action+' helper PID: '+$child.Id);return}
if(-not $child.WaitForExit(10000)){throw ('Helper remains running: '+$child.Id)}
$result=Get-Content -LiteralPath (Join-Path $PSScriptRoot ('..\..\artifacts\clean-vm\hyperv-'+$Action+'.json')) -Raw|ConvertFrom-Json
if($result.status -ne 'ok'){throw $result.error}
if([DateTimeOffset]$result.completedAt -lt $started.AddSeconds(-1)){throw 'Stale helper result'}
if($Action -in @('GuestKey','Screenshot','SelectStandardUser')){
    $python=Join-Path $env:USERPROFILE '.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe'
    & $python (Join-Path $PSScriptRoot 'decode-hyperv-screen.py')
    if($LASTEXITCODE -ne 0){throw 'Could not decode actual guest screen'}
}
Write-Output ($Action+' completed: '+$result.state)
