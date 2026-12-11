#Requires -RunAsAdministrator
$ErrorActionPreference='Stop';$ConfirmPreference='None'
$work=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\artifacts\clean-vm'))
$log=Join-Path $work 'hyperv-configure.log'
function Note([string]$message){Add-Content -LiteralPath $log -Value (([DateTimeOffset]::Now.ToString('o'))+' '+$message) -Encoding UTF8}
try {
 Note 'Checking own initial setup helper'
 $pending=Get-CimInstance Win32_Process -Filter 'ProcessId=25268'
 if($pending -and $pending.CommandLine -like '*create-hyperv-vm.ps1*'){Stop-Process -Id $pending.ProcessId -Force;Note 'Stopped own stalled initial setup helper'}
 Import-Module Hyper-V
 $vm=Get-VM -Name 'Inkstone-Offline-QA'
 if([string]$vm.Id -ne 'be313361-8cdb-4c01-9655-e2caaf45f704' -or $vm.State -ne 'Off'){throw 'Unexpected VM identity or state'}
 $os=Join-Path $work 'windows-hyperv.vhdx';$media=Join-Path $work 'qa-hyperv.vhdx'
 foreach($file in @($os,$media)){if(-not(Test-Path -LiteralPath $file)){throw 'Prepared QA disk missing'}}
 Note 'Setting offline test VM options'
 Set-VM -VM $vm -AutomaticStartAction Nothing -AutomaticStopAction ShutDown -AutomaticCheckpointsEnabled $false -Confirm:$false
 Set-VMProcessor -VM $vm -Count 2 -Confirm:$false
 Get-VMNetworkAdapter -VM $vm | Remove-VMNetworkAdapter -Confirm:$false
 $disks=@(Get-VMHardDiskDrive -VM $vm)
 if($disks.Count -gt 0 -and @($disks|Where-Object {$_.Path -notin @($os,$media)}).Count -gt 0){throw 'Unexpected disk attached; refusing modification'}
 if($disks.Path -notcontains $os){Note 'Attaching existing OS VHDX';Add-VMHardDiskDrive -VM $vm -ControllerType IDE -ControllerNumber 0 -ControllerLocation 0 -Path $os -Confirm:$false;Note 'OS disk attached'}
 if($disks.Path -notcontains $media){Note 'Attaching existing QA data VHDX';Add-VMHardDiskDrive -VM $vm -ControllerType SCSI -Path $media -Confirm:$false;Note 'QA disk attached'}
 [pscustomobject]@{name=$vm.Name;id=[string]$vm.Id;networkAdapters=@(Get-VMNetworkAdapter -VM $vm).Count;osDisk=$os;qaDisk=$media;automaticStart='Nothing';started=$false;createdAt=[DateTimeOffset]::Now.ToString('o')}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $work 'hyperv-machine.json') -Encoding UTF8
 Note 'Configuration complete'
}catch{Note ('FAILED '+$_.Exception.ToString());exit 1}
