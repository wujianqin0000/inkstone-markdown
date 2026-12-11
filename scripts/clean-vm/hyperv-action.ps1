#Requires -RunAsAdministrator
param([ValidateSet('Status','Start','Stop','Initialize','GuestStatus','GuestDiagnostics','DeployCetProbe','RuntimeProbe','StandardStatus','SyncScripts','StandardBaseline','StandardTest','InteractiveTest','ConsoleAccess','Screenshot','GuestKey','SelectStandardUser')][string]$Action='Status',[ValidateSet('Enter','Tab','Down','Up','Esc','SAS','UserName','Password','ShiftTab')][string]$Key='Enter')
$ErrorActionPreference='Stop'
$work=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\artifacts\clean-vm'))
$log=Join-Path $work ('hyperv-'+$Action+'.log')
$record=Join-Path $work ('hyperv-'+$Action+'.json')
function Note([string]$message){Add-Content -LiteralPath $log -Value (([DateTimeOffset]::Now.ToString('o'))+' '+$message) -Encoding UTF8}
$session=$null
try {
 Note ('Starting '+$Action)
 Import-Module Hyper-V
 $vm=Get-VM -Name 'Inkstone-Offline-QA'
 $disks=@(Get-VMHardDiskDrive -VM $vm)
 Note ('Disk inventory: '+(($disks|Select-Object Path,ControllerType,ControllerNumber,ControllerLocation|ConvertTo-Json -Compress) -join ''))
 $os=Join-Path $work 'windows-hyperv.vhdx'
 if($Action -ne 'Status' -and -not($disks.Path -contains $os)){throw 'Unexpected VM disk identity; refusing action'}
 $nics=@(Get-VMNetworkAdapter -VM $vm)
 if($Action -ne 'Status' -and $nics.Count -ne 0){throw 'QA VM must have zero network adapters'}
 if($Action -eq 'Start'){
  Set-VM -VM $vm -AutomaticCheckpointsEnabled $false
  if($vm.State -eq 'Off'){
   foreach($disk in $disks){
    if((Get-Item -LiteralPath $disk.Path).Attributes -band [IO.FileAttributes]::SparseFile){
     Note ('Clearing unsupported sparse-file flag on own guest disk: '+[IO.Path]::GetFileName($disk.Path))
     & fsutil.exe sparse setflag $disk.Path 0 | Out-Null
     if($LASTEXITCODE -ne 0 -or ((Get-Item -LiteralPath $disk.Path).Attributes -band [IO.FileAttributes]::SparseFile)){throw 'Could not prepare non-sparse guest disk'}
    }
   }
  }
  if($vm.State -eq 'Off'){Start-VM -VM $vm;Note 'Started existing guest with no network adapter'}
 }
 if($Action -eq 'Stop' -and $vm.State -eq 'Running'){Stop-VM -VM $vm -Confirm:$false;Note 'Gracefully shut down the owned guest'}
 $guest=$null
 if($Action -eq 'GuestKey'){
  $keyboard=Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_Keyboard -Filter ("SystemName='"+$vm.Id+"'")
  if(@($keyboard).Count -ne 1){throw 'Expected exactly one owned guest keyboard'}
  if($Key -eq 'SAS'){$keyResult=Invoke-CimMethod -InputObject $keyboard -MethodName TypeCtrlAltDel}
  elseif($Key -eq 'ShiftTab'){
   $held=Invoke-CimMethod -InputObject $keyboard -MethodName PressKey -Arguments @{keyCode=[uint32]16}
   try{$keyResult=Invoke-CimMethod -InputObject $keyboard -MethodName TypeKey -Arguments @{keyCode=[uint32]9}}finally{$released=Invoke-CimMethod -InputObject $keyboard -MethodName ReleaseKey -Arguments @{keyCode=[uint32]16}}
  }
  elseif($Key -in @('UserName','Password')){
   $text='InkstoneTest'
   if($Key -eq 'Password'){$text=(Get-Content -LiteralPath (Join-Path $work 'media\bootstrap-secret.json') -Raw|ConvertFrom-Json).standardPassword}
   $keyResult=Invoke-CimMethod -InputObject $keyboard -MethodName TypeText -Arguments @{asciiText=[string]$text}
  }else{$codes=@{Enter=13;Tab=9;Down=40;Up=38;Esc=27};$keyResult=Invoke-CimMethod -InputObject $keyboard -MethodName TypeKey -Arguments @{keyCode=[uint32]$codes[$Key]}}
  if($keyResult.ReturnValue -ne 0){throw ('Guest key operation failed: '+$keyResult.ReturnValue)}
  Note ('Used documented virtual keyboard for the owned guest: '+$Key)
  Start-Sleep -Milliseconds 700
 }
 if($Action -eq 'SelectStandardUser'){
  $mouse=Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_SyntheticMouse -Filter ("SystemName='"+$vm.Id+"'")
  $head=Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_VideoHead -Filter ("SystemName='"+$vm.Id+"'")|Select-Object -First 1
  if(@($mouse).Count -ne 1 -or $head.CurrentHorizontalResolution -ne 1024 -or $head.CurrentVerticalResolution -ne 768){throw 'Unexpected guest input device or screen dimensions'}
  $move=Invoke-CimMethod -InputObject $mouse -MethodName SetAbsolutePosition -Arguments @{horizontalPosition=[int32]120;verticalPosition=[int32]712}
  if($move.ReturnValue -ne 0){throw 'Guest pointer move failed'}
  $down=Invoke-CimMethod -InputObject $mouse -MethodName SetButtonState -Arguments @{buttonIndex=[uint32]1;isDown=$true}
  Start-Sleep -Milliseconds 120
  $up=Invoke-CimMethod -InputObject $mouse -MethodName SetButtonState -Arguments @{buttonIndex=[uint32]1;isDown=$false}
  if($down.ReturnValue -ne 0 -or $up.ReturnValue -ne 0){throw 'Guest user selection failed'}
  Note 'Selected the observed InkstoneTest tile through the guest-only virtual mouse'
  Start-Sleep -Milliseconds 700
 }
 if($Action -in @('Screenshot','GuestKey','SelectStandardUser')){
  $ns='root\virtualization\v2'
  Note 'Querying guest computer through local CIM'
  $computer=Get-CimInstance -Namespace $ns -ClassName Msvm_ComputerSystem -Filter ("Name='"+$vm.Id+"'")
  Note 'Querying current settings association'
  $settings=Get-CimAssociatedInstance -InputObject $computer -Association Msvm_SettingsDefineState -ResultClassName Msvm_VirtualSystemSettingData|Select-Object -First 1
  if($null -eq $settings){throw 'Current guest settings missing'}
  $service=Get-CimInstance -Namespace $ns -ClassName Msvm_VirtualSystemManagementService
  Note 'Requesting actual guest framebuffer'
  $image=Invoke-CimMethod -InputObject $service -MethodName GetVirtualSystemThumbnailImage -Arguments @{TargetSystem=$settings;WidthPixels=[uint16]1024;HeightPixels=[uint16]768}
  Note ('Image output metadata: '+(($image|Get-Member -MemberType Property|Select-Object -ExpandProperty Name) -join ',')+'; bytes='+$image.ImageData.Length)
  if($image.ReturnValue -ne 0 -or $image.ImageData.Length -notin @((1024*768*2),(1024*768*2+4))){throw ('Guest image capture failed: '+$image.ReturnValue)}
  [IO.File]::WriteAllBytes((Join-Path $work 'hyperv-screen.rgb565'),[byte[]]$image.ImageData)
  Note 'Captured guest framebuffer through the documented Hyper-V management API'
 }
 if($Action -eq 'ConsoleAccess'){
  $owner=[Security.Principal.WindowsIdentity]::GetCurrent().Name
  Grant-VMConnectAccess -VMName $vm.Name -UserName $owner
  $old=Get-CimInstance Win32_Process -Filter 'ProcessId=2516'
  if($old -and $old.Name -eq 'vmconnect.exe' -and $old.CommandLine -like '*Inkstone-Offline-QA*'){Stop-Process -Id $old.ProcessId -Force}
  Note ('Granted this user console access to the QA VM only: '+$owner)
 }
 if($Action -in @('Initialize','GuestStatus','GuestDiagnostics','DeployCetProbe','RuntimeProbe','StandardStatus','SyncScripts','StandardBaseline','StandardTest','InteractiveTest')){
  [xml]$xml=Get-Content -LiteralPath (Join-Path $work 'media\install-autounattend.xml') -Raw
  $password=$xml.SelectSingleNode('//*[local-name()="AdministratorPassword"]/*[local-name()="Value"]').InnerText
  $credential=New-Object Management.Automation.PSCredential 'INKSTONE-VM\Administrator',(ConvertTo-SecureString $password -AsPlainText -Force)
  if($Action -in @('StandardStatus','StandardBaseline','StandardTest','RuntimeProbe')){$secret=Get-Content -LiteralPath (Join-Path $work 'media\bootstrap-secret.json') -Raw|ConvertFrom-Json;$credential=New-Object Management.Automation.PSCredential 'INKSTONE-VM\InkstoneTest',(ConvertTo-SecureString $secret.standardPassword -AsPlainText -Force)}
  Note 'Connecting to own guest using PowerShell Direct over VMBus'
  for($attempt=1;$attempt -le 12;$attempt++){
   try{$session=New-PSSession -VMId $vm.Id -Credential $credential;break}catch{if($attempt -eq 12){throw};Note ('Waiting for guest boot, connection attempt '+$attempt);Start-Sleep -Seconds 5}
  }
  if($Action -eq 'GuestDiagnostics'){
   $diagnostics=Invoke-Command -Session $session -ScriptBlock {
    if($env:COMPUTERNAME -ne 'INKSTONE-VM'){throw 'Unexpected guest'}
    $patterns=@('C:\Users\InkstoneTest\AppData\Local\Temp\*edge*.log','C:\Users\InkstoneTest\AppData\Local\Temp\*Edge*\*.log','C:\Users\InkstoneTest\AppData\Local\Microsoft\EdgeUpdate\Log\*.log','C:\ProgramData\Microsoft\EdgeUpdate\Log\*.log','C:\Windows\Temp\*edge*.log')
    foreach($pattern in $patterns){foreach($file in @(Get-ChildItem -Path $pattern -File -ErrorAction SilentlyContinue)){[pscustomobject]@{path=$file.FullName;text=[IO.File]::ReadAllText($file.FullName)}}}
   }
   $diagnostics|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $work 'guest-runtime-diagnostics.json') -Encoding UTF8
   Note 'Saved Microsoft runtime installer diagnostics from the guest'
  }
  if($Action -eq 'RuntimeProbe'){
   $probes=Invoke-Command -Session $session -ScriptBlock {
    if($env:COMPUTERNAME -ne 'INKSTONE-VM' -or $env:USERNAME -ne 'InkstoneTest'){throw 'Unexpected guest identity'}
    $target=Join-Path $env:LOCALAPPDATA 'Programs\InkstoneOfflineQA';$runtime=Join-Path $target '.runtime'
    $env:DOTNET_ROOT=$runtime;$env:DOTNET_ROOT_X64=$runtime;$env:DOTNET_DISABLE_GUI_ERRORS='1'
    $env:PATH=$env:WINDIR+'\System32;'+$env:WINDIR
    foreach($command in @(@('runtime-info',(Join-Path $runtime 'dotnet.exe'),'--info'),@('direct-probe',(Join-Path $target 'Inkstone.App.exe'),'--runtime-probe'),@('launcher-probe',(Join-Path $target 'Inkstone.exe'),'--runtime-probe'),@('compatibility-probe',(Join-Path $target 'Inkstone.CetTest.exe'),'--runtime-probe'))){
     if(-not(Test-Path -LiteralPath $command[1])){continue}
     $start=New-Object Diagnostics.ProcessStartInfo;$start.FileName=$command[1];$start.Arguments=$command[2];$start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.RedirectStandardError=$true;$start.RedirectStandardOutput=$true
     $process=[Diagnostics.Process]::Start($start);$output=$process.StandardOutput.ReadToEndAsync();$errorText=$process.StandardError.ReadToEndAsync()
     if(-not $process.WaitForExit(20000)){$process.Kill();throw 'Runtime diagnostic probe timed out'}
     [pscustomobject]@{label=$command[0];exitCode=$process.ExitCode;stdout=$output.Result;stderr=$errorText.Result;target=$target;runtime=$runtime}
     $process.Dispose()
    }
   }
   $probes|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $work 'guest-runtime-probes.json') -Encoding UTF8
   Note 'Saved actual dotnet host and launcher diagnostic exit codes and errors'
  }
  if($Action -eq 'DeployCetProbe'){
   $destination=Invoke-Command -Session $session -ScriptBlock {
    if($env:COMPUTERNAME -ne 'INKSTONE-VM'){throw 'Unexpected guest'}
    $target='C:\Users\InkstoneTest\AppData\Local\Programs\InkstoneOfflineQA'
    if(-not(Test-Path -LiteralPath (Join-Path $target '.inkstone-install'))){throw 'Owned QA installation missing'}
    Join-Path $target 'Inkstone.CetTest.exe'
   }
   Copy-Item -ToSession $session -LiteralPath (Join-Path $work '..\AppShared\Inkstone.App.exe') -Destination $destination -Force
   Note 'Copied only the new apphost into a separate diagnostic filename; original installed host retained'
  }
  if($Action -eq 'SyncScripts'){
   $source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'guest-check.ps1'))
   $nonce=(Get-Content -LiteralPath (Join-Path $work 'media\inputs.json') -Raw|ConvertFrom-Json).nonce
   Invoke-Command -Session $session -ArgumentList $source,$nonce -ScriptBlock {
    param($code,$expectedNonce)
    if($env:COMPUTERNAME -ne 'INKSTONE-VM'){throw 'Unexpected guest'}
    $drive=Get-PSDrive -PSProvider FileSystem|Where-Object {Test-Path -LiteralPath (Join-Path $_.Root 'INKSTONE-VM-ONLY.tag')}|Select-Object -First 1
    if((Get-Content -LiteralPath (Join-Path $drive.Root 'INKSTONE-VM-ONLY.tag') -Raw).Trim() -ne $expectedNonce){throw 'Guest identity mismatch'}
    [IO.File]::WriteAllText((Join-Path $drive.Root 'guest-check.ps1'),$code,(New-Object Text.UTF8Encoding $true))
    Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name InkstoneOfflineQA -ErrorAction SilentlyContinue
   }
   Note 'Refreshed guarded QA script in the own guest with UTF-8 BOM'
  }
  if($Action -eq 'InteractiveTest'){
   $task=Invoke-Command -Session $session -ScriptBlock {
    $computer=Get-CimInstance Win32_ComputerSystem
    if($env:COMPUTERNAME -ne 'INKSTONE-VM' -or $computer.UserName -ne 'INKSTONE-VM\InkstoneTest'){throw 'Standard account must be logged into the actual desktop first'}
    $shell=@(Get-Process explorer -ErrorAction SilentlyContinue|Where-Object {$_.SessionId -gt 0})
    if($shell.Count -eq 0){throw 'Wait for the actual user desktop to finish starting'}
    $drive=Get-PSDrive -PSProvider FileSystem|Where-Object {Test-Path -LiteralPath (Join-Path $_.Root 'INKSTONE-VM-ONLY.tag')}|Select-Object -First 1
    if(-not(Test-Path -LiteralPath 'C:\InkstoneQA\baseline.ready')){throw 'Clean baseline missing'}
    $principal=New-ScheduledTaskPrincipal -UserId 'INKSTONE-VM\InkstoneTest' -LogonType Interactive -RunLevel Limited
    $action=New-ScheduledTaskAction -Execute powershell.exe -Argument ('-NoProfile -ExecutionPolicy Bypass -File "'+(Join-Path $drive.Root 'guest-check.ps1')+'"')
    $settings=New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 20) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    Register-ScheduledTask -TaskPath '\' -TaskName InkstoneOfflineAcceptance -Principal $principal -Action $action -Settings $settings -Force|Out-Null
    Start-ScheduledTask -TaskPath '\' -TaskName InkstoneOfflineAcceptance
    [pscustomobject]@{consoleUser=$computer.UserName;sessionId=$shell[0].SessionId;logonType='Interactive';runLevel='Limited';task='\InkstoneOfflineAcceptance'}
   }
   $task|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $work 'interactive-test-task.json') -Encoding UTF8
   Note 'Started actual desktop acceptance using the existing standard interactive token'
  }
  if($Action -in @('StandardBaseline','StandardTest')){
   Note 'Running existing QA harness under actual non-administrator guest credentials'
   Invoke-Command -Session $session -ArgumentList $Action -ScriptBlock {
    param($phase)
    if($env:COMPUTERNAME -ne 'INKSTONE-VM' -or $env:USERNAME -ne 'InkstoneTest'){throw 'Unexpected test identity'}
    $drive=Get-PSDrive -PSProvider FileSystem|Where-Object {Test-Path -LiteralPath (Join-Path $_.Root 'INKSTONE-VM-ONLY.tag')}|Select-Object -First 1
    $ready=Test-Path -LiteralPath 'C:\InkstoneQA\baseline.ready'
    if(($phase -eq 'StandardBaseline' -and $ready) -or ($phase -eq 'StandardTest' -and -not $ready)){throw 'Wrong QA phase for current guest state'}
    $arguments='-NoProfile -ExecutionPolicy Bypass -File "'+(Join-Path $drive.Root 'guest-check.ps1')+'"'
    $child=Start-Process -FilePath powershell.exe -ArgumentList $arguments -RedirectStandardOutput 'C:\InkstoneQA\child-output.txt' -RedirectStandardError 'C:\InkstoneQA\child-error.txt' -PassThru
    $childSession=$child.SessionId;$childHandle=$child.Handle;$child.WaitForExit();$child.Refresh()
    [pscustomobject]@{exitCode=$child.ExitCode;sessionId=$childSession;errorText=[IO.File]::ReadAllText('C:\InkstoneQA\child-error.txt')}
   }|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $work ('hyperv-'+$Action+'-child.json')) -Encoding UTF8
   Note 'Harness exited; authoritative FAT evidence will be collected read-only after guest shutdown'
  }
  $guest=Invoke-Command -Session $session -ArgumentList $Action -ScriptBlock {
   param($requested)
   if($env:COMPUTERNAME -ne 'INKSTONE-VM'){throw 'Unexpected guest computer'}
   $computer=Get-CimInstance Win32_ComputerSystem
   if($computer.Manufacturer -ne 'Microsoft Corporation' -or $computer.Model -ne 'Virtual Machine'){throw 'Unexpected guest hardware'}
   $media=Get-PSDrive -PSProvider FileSystem | Where-Object {Test-Path -LiteralPath (Join-Path $_.Root 'INKSTONE-VM-ONLY.tag')} | Select-Object -First 1
   if($null -eq $media){throw 'Guest QA volume missing'}
   if($requested -eq 'Initialize'){& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $media.Root 'guest-bootstrap.ps1') -Manual | Out-Null;if($LASTEXITCODE -ne 0){throw 'Guest initialization failed'}}
   $messages=@();$result=$null;$before=$null
   if(Test-Path -LiteralPath (Join-Path $media.Root 'Results\guest.log')){$messages=@(Get-Content -LiteralPath (Join-Path $media.Root 'Results\guest.log') -Tail 12|ForEach-Object {''+$_})}
   if(Test-Path -LiteralPath (Join-Path $media.Root 'Results\result.json')){$result=Get-Content -LiteralPath (Join-Path $media.Root 'Results\result.json') -Raw|ConvertFrom-Json}
   if(Test-Path -LiteralPath (Join-Path $media.Root 'Results\before.json')){$before=Get-Content -LiteralPath (Join-Path $media.Root 'Results\before.json') -Raw|ConvertFrom-Json}
   [pscustomobject]@{computer=$env:COMPUTERNAME;user=$env:USERNAME;isAdministrator=([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator);consoleUser=$computer.UserName;mediaRoot=$media.Root;processes=@(Get-Process -ErrorAction SilentlyContinue|Where-Object {$_.Name -match 'LogonUI|explorer|Inkstone|powershell|msedgewebview2'}|Select-Object Name,Id,SessionId);log=$messages;result=$result;before=$before}
  }
 }
 $vm=Get-VM -Id $vm.Id
 [pscustomobject]@{status='ok';action=$Action;vmId=[string]$vm.Id;state=[string]$vm.State;networkAdapters=$nics.Count;disks=@($disks|Select-Object Path,ControllerType,ControllerNumber,ControllerLocation);guest=$guest;completedAt=[DateTimeOffset]::Now.ToString('o')} |ConvertTo-Json -Depth 14|Set-Content -LiteralPath $record -Encoding UTF8
 Note 'Completed'
}catch{
 Note ('FAILED '+$_.Exception.Message)
 [pscustomobject]@{status='failed';action=$Action;error=$_.Exception.ToString();stack=$_.ScriptStackTrace}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath $record -Encoding UTF8
 exit 1
}finally{if($null -ne $session){Remove-PSSession $session}}
