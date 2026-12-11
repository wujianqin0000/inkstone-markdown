#Requires -RunAsAdministrator
$ErrorActionPreference='Stop'
$name='Inkstone-Offline-QA'
$work=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\artifacts\clean-vm'))
$os=Join-Path $work 'windows-hyperv.vhdx'
$media=Join-Path $work 'qa-hyperv.vhdx'
if(-not(Test-Path -LiteralPath $os) -or -not(Test-Path -LiteralPath $media)){throw 'Prepared QA disks are missing'}
Import-Module Hyper-V
if(Get-VM -Name $name -ErrorAction SilentlyContinue){throw 'Refusing to replace an existing VM with this name'}
$vm=New-VM -Name $name -Generation 1 -MemoryStartupBytes 6GB -VHDPath $os -Path (Join-Path $work 'hyperv')
Set-VM -VM $vm -AutomaticStartAction Nothing -AutomaticStopAction ShutDown
Set-VM -VM $vm -AutomaticCheckpointsEnabled $false
Set-VMProcessor -VM $vm -Count 2
Get-VMNetworkAdapter -VM $vm | Remove-VMNetworkAdapter
Add-VMHardDiskDrive -VM $vm -ControllerType SCSI -Path $media
[pscustomobject]@{name=$name;id=[string]$vm.Id;networkAdapters=0;osDisk=$os;qaDisk=$media;automaticStart='Nothing';started=$false;createdAt=[DateTimeOffset]::Now.ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $work 'hyperv-machine.json') -Encoding UTF8
Write-Output 'Created the offline QA VM without starting it. No host network switch was created.'
