$ErrorActionPreference='Stop'
$root='C:\InkstoneQA'
if($env:COMPUTERNAME -ne 'INKSTONE-VM' -or $env:USERNAME -ne 'InkstoneTest' -or -not(Test-Path -LiteralPath (Join-Path $root 'vm-identity.json'))){throw 'Guest-only QA entry point; refusing to run here.'}
$machine=Get-CimInstance Win32_ComputerSystem
if($machine.Manufacturer -ne 'Inkstone QA' -and -not($machine.Manufacturer -eq 'Microsoft Corporation' -and $machine.Model -eq 'Virtual Machine')){throw 'Unexpected hardware identity'}
$media=Get-PSDrive -PSProvider FileSystem | Where-Object {Test-Path -LiteralPath (Join-Path $_.Root 'INKSTONE-VM-ONLY.tag')} | Select-Object -First 1
if($null -eq $media){throw 'QA media missing'}
$context=Get-Content -LiteralPath (Join-Path $media.Root 'inputs.json') -Raw | ConvertFrom-Json
$identity=Get-Content -LiteralPath (Join-Path $root 'vm-identity.json') -Raw | ConvertFrom-Json
if($context.nonce -ne $identity.nonce){throw 'VM and QA media do not match'}
$resultRoot=Join-Path $media.Root 'Results'
New-Item -ItemType Directory -Path $resultRoot -Force | Out-Null
$checks=New-Object 'Collections.Generic.List[string]'
$serial=$null
if($machine.Manufacturer -eq 'Inkstone QA'){try {$serial=New-Object IO.Ports.SerialPort 'COM1',115200,'None',8,'One';$serial.WriteTimeout=200;$serial.Open()}catch{}}
function Log([string]$message) {
    $line=([DateTimeOffset]::Now.ToString('o'))+' '+$message
    Add-Content -LiteralPath (Join-Path $resultRoot 'guest.log') -Value $line -Encoding UTF8
    if($null -ne $serial -and $serial.IsOpen){$serial.WriteLine($message)}
}
function Check([bool]$condition,[string]$label) {if(-not $condition){throw $label};$checks.Add($label);Log ('PASS '+$label)}
function WriteJson([string]$file,$value) {$value|ConvertTo-Json -Depth 12|Set-Content -LiteralPath (Join-Path $resultRoot $file) -Encoding UTF8}
function Run([string]$exe,[string]$arguments,[int]$timeout=240000,[bool]$watchWebView=$false) {
    $start=New-Object Diagnostics.ProcessStartInfo
    $start.FileName=$exe;$start.Arguments=$arguments;$start.UseShellExecute=$false;$start.CreateNoWindow=$true
    $process=[Diagnostics.Process]::Start($start);$deadline=[DateTime]::UtcNow.AddMilliseconds($timeout)
    try {
        while(-not $process.WaitForExit(250)) {
            if([DateTime]::UtcNow -gt $deadline){try{$process.Kill()}catch{};throw ('Timed out: '+[IO.Path]::GetFileName($exe))}
            if($watchWebView) {
                foreach($child in @(Get-Process -ErrorAction SilentlyContinue | Where-Object {$_.ProcessName -like 'Inkstone-WebView2-*'})) {
                    if(-not $script:runtimeProcessSeen){$script:runtimeProcessSeen=$true;Log 'PACKAGED_WEBVIEW2_INSTALLER_OBSERVED'}
                    try {$script:runtimeInstallerPath=$child.Path}catch{}
                }
            }
        }
        return $process.ExitCode
    }finally{$process.Dispose()}
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class InkstoneGuestProbe {
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]public static extern bool SetDllDirectory(string path);
 [DllImport("WebView2Loader.dll",CharSet=CharSet.Unicode,CallingConvention=CallingConvention.StdCall)]public static extern int GetAvailableCoreWebView2BrowserVersionString(string path,out IntPtr version);
}
'@
[void][InkstoneGuestProbe]::SetDllDirectory($media.Root)
function WebViewState {
    $entries=@();$guid='{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    foreach($hive in @([Microsoft.Win32.RegistryHive]::CurrentUser,[Microsoft.Win32.RegistryHive]::LocalMachine)) {
        foreach($view in @([Microsoft.Win32.RegistryView]::Registry32,[Microsoft.Win32.RegistryView]::Registry64)) {
            $base=[Microsoft.Win32.RegistryKey]::OpenBaseKey($hive,$view)
            try {$key=$base.OpenSubKey('Software\Microsoft\EdgeUpdate\Clients\'+$guid);if($null -ne $key){try{$pv=[string]$key.GetValue('pv');$version=$null;$valid=[version]::TryParse($pv,[ref]$version) -and $version -gt [version]'0.0.0.0';$entries+=@{hive=$hive.ToString();view=$view.ToString();pv=$pv;valid=$valid}}finally{$key.Dispose()}}}finally{$base.Dispose()}
        }
    }
    $files=@()
    foreach($folder in @((Join-Path ${env:ProgramFiles(x86)} 'Microsoft\EdgeWebView\Application'),(Join-Path $env:ProgramFiles 'Microsoft\EdgeWebView\Application'),(Join-Path $env:LOCALAPPDATA 'Microsoft\EdgeWebView\Application'))) {
        if(Test-Path -LiteralPath $folder){$files+=@(Get-ChildItem -LiteralPath $folder -Filter msedgewebview2.exe -File -Recurse -ErrorAction SilentlyContinue|Select-Object -ExpandProperty FullName)}
    }
    $pointer=[IntPtr]::Zero;$hr=[InkstoneGuestProbe]::GetAvailableCoreWebView2BrowserVersionString($null,[ref]$pointer);$nativeVersion=$null
    try{if($pointer -ne [IntPtr]::Zero){$nativeVersion=[Runtime.InteropServices.Marshal]::PtrToStringUni($pointer)}}finally{if($pointer -ne [IntPtr]::Zero){[Runtime.InteropServices.Marshal]::FreeCoTaskMem($pointer)}}
    return @{registry=$entries;registryInstalled=(@($entries|Where-Object {$_.valid}).Count -gt 0);runtimeFiles=$files;nativeHResult=$hr;nativeVersion=$nativeVersion;nativeAvailable=($hr -eq 0 -and -not [string]::IsNullOrWhiteSpace($nativeVersion))}
}
try {
    Log 'GUEST_QA_STARTED'
    $admin=([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    Check (-not $admin) 'installer is tested from a standard non-administrator account'
    $interfaces=@([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()|Where-Object {$_.NetworkInterfaceType -ne [Net.NetworkInformation.NetworkInterfaceType]::Loopback -and $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up})
    Check ($interfaces.Count -eq 0) 'guest has no active non-loopback network interface'
    $before=WebViewState
    Check (-not $before.registryInstalled) 'no WebView2 installation in either registry view or hive'
    Check ($before.runtimeFiles.Count -eq 0) 'no WebView2 runtime executable in installation locations'
    Check (-not $before.nativeAvailable) 'native WebView2 loader confirms runtime is unavailable'
    Check (-not(Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.WindowsDesktop.App'))) 'no preinstalled shared .NET desktop runtime'
    $os=Get-CimInstance Win32_OperatingSystem
    WriteJson 'before.json' @{nonce=$context.nonce;computer=$env:COMPUTERNAME;user=$env:USERNAME;isAdministrator=$admin;sessionId=[Diagnostics.Process]::GetCurrentProcess().SessionId;userInteractive=[Environment]::UserInteractive;os=@{caption=$os.Caption;version=$os.Version;architecture=$os.OSArchitecture};webview=$before;activeNetworkInterfaces=$interfaces.Count;checks=@($checks.ToArray())}
    if(-not(Test-Path -LiteralPath (Join-Path $root 'baseline.ready'))) {
        Set-Content -LiteralPath (Join-Path $root 'baseline.ready') -Value $context.nonce -Encoding ASCII
        Log 'BASELINE_READY_NO_WEBVIEW2';exit 0
    }
    $installer=Join-Path $media.Root 'installer.exe'
    Check (([Diagnostics.Process]::GetCurrentProcess().SessionId -gt 0) -and [Environment]::UserInteractive) 'installation and exports run in the actual interactive desktop session'
    Check ((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant() -eq $context.installerSha256) 'candidate installer matches the verified host package'
    Check ($context.version -match '^\d+\.\d+\.\d+$' -and (Get-Item -LiteralPath $installer).VersionInfo.FileVersion -eq ($context.version+'.0')) 'candidate version matches release receipt'
    $target=Join-Path $env:LOCALAPPDATA 'Programs\InkstoneOfflineQA'
    Check (-not(Test-Path -LiteralPath $target)) 'installation target is initially absent'
    $script:runtimeProcessSeen=$false;$script:runtimeInstallerPath=$null
    Log 'OFFLINE_INSTALL_START'
    $exit=Run $installer ('--silent --no-register --target "'+$target+'"') 600000 $true
    if($exit -ne 0){$log=Join-Path $env:TEMP 'Inkstone-setup-error.txt';if(Test-Path -LiteralPath $log){Copy-Item -LiteralPath $log -Destination (Join-Path $resultRoot 'installer-error.txt') -Force}}
    Check ($exit -eq 0) 'complete installer succeeds without network or administrator elevation'
    Check $script:runtimeProcessSeen 'actual embedded WebView2 offline installer process was executed'
    $after=WebViewState;WriteJson 'after.json' $after
    Check $after.registryInstalled 'WebView2 installation is registered after offline setup'
    Check ($after.runtimeFiles.Count -gt 0) 'WebView2 runtime files were physically installed'
    Check $after.nativeAvailable 'native loader discovers the newly installed WebView2 runtime'
    Check ((Get-Content -LiteralPath (Join-Path $target '.inkstone-runtime-mode') -Raw).StartsWith('private')) 'private .NET fallback was deployed offline'
    $env:INKSTONE_DATA_DIR=Join-Path $root 'profile';$env:DOTNET_ROOT='';$env:DOTNET_ROOT_X64=''
    $env:PATH=$env:WINDIR+'\System32;'+$env:WINDIR
    $fixture=Join-Path $media.Root 'Samples\综合验收.md';$output=Join-Path $resultRoot 'export'
    Log 'THREE_FORMAT_EXPORT_START'
    Check ((Run (Join-Path $target 'Inkstone.exe') ('--verify "'+$fixture+'" --out "'+$output+'"')) -eq 0) 'installed application exports without SDK developer tools or Microsoft Office'
    $report=Get-Content -LiteralPath (Join-Path $output 'report.json') -Raw | ConvertFrom-Json
    Check ($report.status -eq 'passed' -and $report.warnings.Count -eq 0) 'three-format verification reports no conversion warnings'
    Check ($report.imageCount -eq 1 -and $report.diagramCount -eq 2 -and $report.roundtrip) 'local image both diagrams and Unicode save roundtrip survive'
    $html=[IO.File]::ReadAllText((Join-Path $output 'document.html'))
    Check ($html.Contains('END_OF_DOCUMENT_墨阅_2026') -and $html.Contains('data:image/') -and $html.Contains('katex')) 'offline HTML includes final text embedded images and equations'
    foreach($name in @('document.pdf','document-landscape.pdf')) {
        $data=[IO.File]::ReadAllBytes((Join-Path $output $name));Check ($data.Length -gt 10000 -and [Text.Encoding]::ASCII.GetString($data,0,5) -eq '%PDF-') ('valid '+$name+' generated')
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead((Join-Path $output 'document.docx'))
    try {
        $reader=New-Object IO.StreamReader ($zip.GetEntry('word/document.xml').Open())
        try{[xml]$xml=$reader.ReadToEnd()}finally{$reader.Dispose()}
        $ns=New-Object Xml.XmlNamespaceManager $xml.NameTable;$ns.AddNamespace('w','http://schemas.openxmlformats.org/wordprocessingml/2006/main');$ns.AddNamespace('m','http://schemas.openxmlformats.org/officeDocument/2006/math')
        Check ($xml.SelectNodes('//m:oMath',$ns).Count -eq 5) 'Word retains five native editable mathematical objects'
        Check ($xml.SelectNodes('//w:tbl',$ns).Count -eq 1) 'Word retains an editable table'
        Check (@($zip.Entries|Where-Object {$_.FullName.StartsWith('word/media/')}).Count -eq 3) 'Word embeds the local image and both diagrams'
        Check (($xml.SelectNodes('//w:t',$ns)|ForEach-Object {$_.InnerText}) -join '' -like '*END_OF_DOCUMENT_墨阅_2026*') 'Word retains the final Unicode text marker'
    }finally{$zip.Dispose()}
    $modes=Join-Path $resultRoot 'mode-checks'
    Check ((Run (Join-Path $target 'Inkstone.exe') ('--verify-modes --out "'+$modes+'"')) -eq 0) 'reading editing undo find and update controls work in the clean guest'
    $modeReport=Get-Content -LiteralPath (Join-Path $modes 'mode-report.json') -Raw|ConvertFrom-Json
    Check ($modeReport.checks.Count -eq 14) 'all fourteen actual-window mode checks pass'
    Check ((Run $installer ('--silent --no-register --target "'+$target+'"') 600000) -eq 0) 'offline reinstall succeeds with the newly installed runtime present'
    WriteJson 'result.json' @{status='passed';version=$context.version;nonce=$context.nonce;checks=@($checks.ToArray());before=$before;after=$after;runtimeInstallerProcessObserved=$script:runtimeProcessSeen;runtimeInstallerPath=$script:runtimeInstallerPath;os=@{caption=$os.Caption;version=$os.Version};standardUser=$true;sessionId=[Diagnostics.Process]::GetCurrentProcess().SessionId;userInteractive=[Environment]::UserInteractive;networkInterfaceCount=0;export=$report;modeChecks=$modeReport.checks.Count}
    Log 'ALL_CLEAN_GUEST_CHECKS_PASSED'
}catch {
    WriteJson 'result.json' @{status='failed';error=$_.Exception.ToString();stack=$_.ScriptStackTrace;checks=@($checks.ToArray());nonce=$context.nonce}
    Log ('GUEST_QA_FAILED '+$_.Exception.Message)
}finally {
    if($null -ne $serial){$serial.Dispose()}
    & shutdown.exe /s /t 8 /f
}
