param([switch]$Manual)
$ErrorActionPreference='Stop'
if($env:COMPUTERNAME -ne 'INKSTONE-VM' -or $env:USERNAME -ne 'Administrator'){throw 'This bootstrap is only for the disposable Inkstone VM.'}
$machine=Get-CimInstance Win32_ComputerSystem
if($machine.Manufacturer -ne 'Inkstone QA' -and -not($machine.Manufacturer -eq 'Microsoft Corporation' -and $machine.Model -eq 'Virtual Machine')){throw 'Unexpected machine; refusing guest bootstrap.'}
$media=Get-PSDrive -PSProvider FileSystem | Where-Object {Test-Path -LiteralPath (Join-Path $_.Root 'INKSTONE-VM-ONLY.tag')} | Select-Object -First 1
if($null -eq $media){throw 'QA media not found'}
$root='C:\InkstoneQA'
New-Item -ItemType Directory -Path $root -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $media.Root 'guest-check.ps1') -Destination (Join-Path $root 'guest-check.ps1') -Force
@'
$media=Get-PSDrive -PSProvider FileSystem | Where-Object {Test-Path -LiteralPath (Join-Path $_.Root 'INKSTONE-VM-ONLY.tag')} | Select-Object -First 1
if($null -ne $media){& (Join-Path $media.Root 'guest-check.ps1')}
'@ | Set-Content -LiteralPath (Join-Path $root 'entry.ps1') -Encoding UTF8
$identity=Get-Content -LiteralPath (Join-Path $media.Root 'inputs.json') -Raw | ConvertFrom-Json
$identity | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $root 'vm-identity.json') -Encoding UTF8
& icacls.exe $root /grant '*S-1-5-32-545:(OI)(CI)M' /T /Q | Out-Null
if($LASTEXITCODE -ne 0){throw 'Could not prepare standard-user QA directory'}
$run='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
Remove-ItemProperty -Path $run -Name InkstoneBootstrap -ErrorAction SilentlyContinue
Remove-ItemProperty -Path $run -Name InkstoneOfflineQA -ErrorAction SilentlyContinue
Write-Output 'QA initialized. Sign out and log in as InkstoneTest manually. Autologon settings were not changed.'
