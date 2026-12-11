#Requires -RunAsAdministrator
$ErrorActionPreference='Stop'
$work=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\artifacts\clean-vm'))
if(-not(Test-Path -LiteralPath (Join-Path $work 'windows-hyperv.vhdx'))){throw 'Prepared disposable guest disk is missing'}
$record=Join-Path $work 'hyperv-enable-result.json'
try {
    $before=Get-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All
    $operation=Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All -All -NoRestart
    $after=Get-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All
    [pscustomobject]@{status='enabled';before=[string]$before.State;after=[string]$after.State;restartNeeded=[bool]$operation.RestartNeeded;automaticRestartRequested=$false;completedAt=[DateTimeOffset]::Now.ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath $record -Encoding UTF8
}catch {
    [pscustomobject]@{status='failed';error=$_.Exception.Message;automaticRestartRequested=$false;completedAt=[DateTimeOffset]::Now.ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath $record -Encoding UTF8
    exit 1
}
