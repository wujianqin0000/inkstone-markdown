import argparse,ctypes,hashlib,json,secrets,shutil,sys,xml.etree.ElementTree as E
from pathlib import Path

ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'.cache/vm-python'))
from pyfatfs.PyFat import PyFat
from pyfatfs.PyFatFS import PyFatFS

parser=argparse.ArgumentParser();parser.add_argument('--refresh',action='store_true');parser.add_argument('--rebuild',action='store_true');parser.add_argument('--update-candidate',action='store_true');args=parser.parse_args()
if args.rebuild and not args.refresh:parser.error('--rebuild requires --refresh to preserve VM identity')
if args.update_candidate and not args.refresh:parser.error('--update-candidate requires --refresh')
work=ROOT/'artifacts/clean-vm';work.mkdir(parents=True,exist_ok=True)
for control_path in work.glob('control-*.json'):
    control=json.loads(control_path.read_text(encoding='utf8'))
    kernel=ctypes.windll.kernel32;kernel.OpenProcess.restype=ctypes.c_void_p
    kernel.GetExitCodeProcess.argtypes=[ctypes.c_void_p,ctypes.POINTER(ctypes.c_ulong)]
    kernel.CloseHandle.argtypes=[ctypes.c_void_p]
    handle=kernel.OpenProcess(0x1000,False,control['pid'])
    if handle:
        code=ctypes.c_ulong()
        try:
            if kernel.GetExitCodeProcess(handle,ctypes.byref(code)) and code.value==259:
                raise RuntimeError('Power off the test VM before modifying its USB image')
        finally:kernel.CloseHandle(handle)
media=work/'media';media.mkdir(exist_ok=True)
receipt=json.loads((ROOT/'dist/build-receipt.json').read_text(encoding='utf-8-sig'))
if receipt['Version']!=json.loads((ROOT/'package.json').read_text(encoding='utf8'))['version']:raise RuntimeError('Candidate and source versions differ')
image=work/'qa-media.img'
if not args.refresh:
    nonce=secrets.token_hex(16);admin_password='Qa!'+secrets.token_hex(12)+'7a';standard_password='Qt!'+secrets.token_hex(12)+'7a'
    context={'nonce':nonce,'installerSha256':receipt['SHA256'],'version':receipt['Version'],'purpose':'disposable offline Windows WebView2 test'}
    (media/'inputs.json').write_text(json.dumps(context,indent=2),encoding='utf-8-sig')
    (media/'bootstrap-secret.json').write_text(json.dumps({'standardPassword':standard_password}),encoding='utf-8-sig')
    (media/'INKSTONE-VM-ONLY.tag').write_text(nonce,encoding='ascii')
    NS='urn:schemas-microsoft-com:unattend';WCM='http://schemas.microsoft.com/WMIConfig/2002/State'
    E.register_namespace('',NS);E.register_namespace('wcm',WCM)
    def element(parent,tag,text=None,**attrs):
        child=E.SubElement(parent,'{'+NS+'}'+tag,attrs)
        if text is not None:child.text=str(text)
        return child
    unattend=E.Element('{'+NS+'}unattend')
    def component(settings,name):return element(settings,'component',name=name,processorArchitecture='amd64',publicKeyToken='31bf3856ad364e35',language='neutral',versionScope='nonSxS')
    winpe=element(unattend,'settings',**{'pass':'windowsPE'})
    intl=component(winpe,'Microsoft-Windows-International-Core-WinPE')
    lang=element(intl,'SetupUILanguage');element(lang,'UILanguage','zh-CN')
    for key,value in {'InputLocale':'0804:00000804','SystemLocale':'zh-CN','UILanguage':'zh-CN','UserLocale':'zh-CN'}.items():element(intl,key,value)
    setup=component(winpe,'Microsoft-Windows-Setup');configuration=element(setup,'DiskConfiguration')
    disk=element(configuration,'Disk',**{'{'+WCM+'}action':'add'});element(disk,'DiskID','0');element(disk,'WillWipeDisk','true')
    creates=element(disk,'CreatePartitions')
    for order,size in [(1,'550'),(2,None)]:
        partition=element(creates,'CreatePartition',**{'{'+WCM+'}action':'add'});element(partition,'Order',order);element(partition,'Type','Primary');element(partition,'Size',size) if size else element(partition,'Extend','true')
    modifies=element(disk,'ModifyPartitions')
    for order,label in [(1,'System'),(2,'Windows')]:
        partition=element(modifies,'ModifyPartition',**{'{'+WCM+'}action':'add'});element(partition,'Order',order);element(partition,'PartitionID',order);element(partition,'Format','NTFS');element(partition,'Label',label)
        element(partition,'Active','true') if order==1 else element(partition,'Letter','C')
    element(configuration,'WillShowUI','OnError')
    install=element(element(setup,'ImageInstall'),'OSImage');meta=element(element(install,'InstallFrom'),'MetaData',**{'{'+WCM+'}action':'add'});element(meta,'Key','/IMAGE/INDEX');element(meta,'Value','1')
    destination=element(install,'InstallTo');element(destination,'DiskID','0');element(destination,'PartitionID','2');element(install,'WillShowUI','OnError')
    data=element(setup,'UserData');element(data,'AcceptEula','true');element(data,'FullName','Inkstone QA');element(data,'Organization','Local software validation')
    specialize=element(unattend,'settings',**{'pass':'specialize'});shell=component(specialize,'Microsoft-Windows-Shell-Setup');element(shell,'ComputerName','INKSTONE-VM');element(shell,'TimeZone','China Standard Time')
    intl=component(specialize,'Microsoft-Windows-International-Core')
    for key,value in {'InputLocale':'0804:00000804','SystemLocale':'zh-CN','UILanguage':'zh-CN','UserLocale':'zh-CN'}.items():element(intl,key,value)
    oobe=element(unattend,'settings',**{'pass':'oobeSystem'});shell=component(oobe,'Microsoft-Windows-Shell-Setup')
    intl=component(oobe,'Microsoft-Windows-International-Core')
    for key,value in {'InputLocale':'0804:00000804','SystemLocale':'zh-CN','UILanguage':'zh-CN','UserLocale':'zh-CN'}.items():element(intl,key,value)
    options=element(shell,'OOBE')
    for key in ['HideEULAPage','HideOEMRegistrationScreen','HideOnlineAccountScreens','HideWirelessSetupInOOBE']:element(options,key,'true')
    element(options,'ProtectYourPC','1');element(options,'NetworkLocation','Work')
    accounts=element(shell,'UserAccounts');password=element(accounts,'AdministratorPassword');element(password,'Value',admin_password);element(password,'PlainText','true')
    local=element(element(accounts,'LocalAccounts'),'LocalAccount',**{'{'+WCM+'}action':'add'});password=element(local,'Password');element(password,'Value',standard_password);element(password,'PlainText','true');element(local,'Name','InkstoneTest');element(local,'DisplayName','Inkstone Test');element(local,'Group','Users')
    logon=element(shell,'AutoLogon');password=element(logon,'Password');element(password,'Value',admin_password);element(password,'PlainText','true');element(logon,'Enabled','true');element(logon,'LogonCount','1');element(logon,'Username','Administrator')
    commands=element(shell,'FirstLogonCommands');command=element(commands,'SynchronousCommand',**{'{'+WCM+'}action':'add'});element(command,'Order','1');element(command,'Description','Prepare disposable standard-user test')
    invocation='powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$d=Get-PSDrive -PSProvider FileSystem | Where-Object {Test-Path -LiteralPath ($_.Root+\'INKSTONE-VM-ONLY.tag\')} | Select-Object -First 1; & ($d.Root+\'guest-bootstrap.ps1\')"'
    element(command,'CommandLine',invocation)
    E.ElementTree(unattend).write(media/'autounattend.xml',encoding='utf-8',xml_declaration=True)
    shutil.copyfile(ROOT/('dist/墨阅Markdown-'+receipt['Version']+'-安装程序.exe'),media/'installer.exe')
    shutil.copyfile(ROOT/'artifacts/AppShared/WebView2Loader.dll',media/'WebView2Loader.dll')
    shutil.copytree(ROOT/'samples',media/'Samples',dirs_exist_ok=True)
if args.update_candidate:
    context=json.loads((media/'inputs.json').read_text(encoding='utf-8-sig'))
    context['installerSha256']=receipt['SHA256'];context['version']=receipt['Version']
    (media/'inputs.json').write_text(json.dumps(context,indent=2),encoding='utf-8-sig')
    shutil.copyfile(ROOT/('dist/墨阅Markdown-'+receipt['Version']+'-安装程序.exe'),media/'installer.exe')
for script in ['guest-bootstrap.ps1','guest-check.ps1']:
    (media/script).write_text((ROOT/'scripts/clean-vm'/script).read_text(encoding='utf8'),encoding='utf-8-sig')
if not args.refresh or args.rebuild:
    with image.open('wb') as output:output.truncate(1024*1024*1024)
    filesystem=PyFat();filesystem.mkfs(str(image),fat_type=PyFat.FAT_TYPE_FAT32,size=1024*1024*1024,label='INKSTONEQA');filesystem.close()
with PyFatFS(str(image),preserve_case=True) as fs:
    for source in sorted(media.rglob('*')):
        relative=source.relative_to(media).as_posix()
        if source.is_dir():fs.makedirs(relative,recreate=True)
        else:
            parent=source.parent.relative_to(media).as_posix()
            if parent!='.':fs.makedirs(parent,recreate=True)
            if fs.exists(relative):fs.remove(relative)
            with source.open('rb') as input_file,fs.openbin(relative,'w') as output:shutil.copyfileobj(input_file,output,1024*1024)
print('Prepared offline QA USB image; no host disks or settings were changed.')
