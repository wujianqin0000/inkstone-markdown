"""Prepare a WinPE-only recovery command for this disposable guest's autologon."""
import ctypes,json,sys,xml.etree.ElementTree as E
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2];sys.path.insert(0,str(ROOT/'.cache/vm-python'))
from pyfatfs.PyFatFS import PyFatFS
work=ROOT/'artifacts/clean-vm';media=work/'media'
control=json.loads((work/'control-baseline.json').read_text(encoding='utf8'))
k=ctypes.windll.kernel32;k.OpenProcess.restype=ctypes.c_void_p
k.GetExitCodeProcess.argtypes=[ctypes.c_void_p,ctypes.POINTER(ctypes.c_ulong)];k.CloseHandle.argtypes=[ctypes.c_void_p]
h=k.OpenProcess(0x1000,False,control['pid'])
if h:
    code=ctypes.c_ulong()
    try:
        if k.GetExitCodeProcess(h,ctypes.byref(code)) and code.value==259:raise RuntimeError('Stop VM first')
    finally:k.CloseHandle(h)
original=media/'install-autounattend.xml'
if not original.exists():original.write_bytes((media/'autounattend.xml').read_bytes())
ns={'u':'urn:schemas-microsoft-com:unattend'}
password=E.parse(original).find('.//u:AdministratorPassword/u:Value',ns).text
assert password.startswith('Qa!') and password[3:-2].isalnum()
script=r'''@echo off
if not exist X:\Windows\System32\wpeutil.exe exit /b 1
set QAOS=
for %%d in (C D E F G H I) do if exist %%d:\Windows\System32\config\SYSTEM set QAOS=%%d:
if not defined QAOS exit /b 2
reg load HKLM\INKSTONE_QA_SYSTEM %QAOS%\Windows\System32\config\SYSTEM >nul
if errorlevel 1 exit /b 3
reg query HKLM\INKSTONE_QA_SYSTEM\ControlSet001\Control\ComputerName\ComputerName /v ComputerName | findstr /i /c:"INKSTONE-VM" >nul
if errorlevel 1 goto unloadsystem
reg unload HKLM\INKSTONE_QA_SYSTEM >nul
reg load HKLM\INKSTONE_QA_OFFLINE %QAOS%\Windows\System32\config\SOFTWARE >nul
if errorlevel 1 exit /b 4
reg add "HKLM\INKSTONE_QA_OFFLINE\Microsoft\Windows NT\CurrentVersion\Winlogon" /v AutoAdminLogon /t REG_SZ /d 1 /f >nul
reg add "HKLM\INKSTONE_QA_OFFLINE\Microsoft\Windows NT\CurrentVersion\Winlogon" /v DefaultUserName /t REG_SZ /d Administrator /f >nul
reg add "HKLM\INKSTONE_QA_OFFLINE\Microsoft\Windows NT\CurrentVersion\Winlogon" /v DefaultDomainName /t REG_SZ /d INKSTONE-VM /f >nul
reg add "HKLM\INKSTONE_QA_OFFLINE\Microsoft\Windows NT\CurrentVersion\Winlogon" /v DefaultPassword /t REG_SZ /d __PASSWORD__ /f >nul
reg delete "HKLM\INKSTONE_QA_OFFLINE\Microsoft\Windows NT\CurrentVersion\Winlogon" /v AutoLogonCount /f >nul 2>nul
reg add "HKLM\INKSTONE_QA_OFFLINE\Microsoft\Windows\CurrentVersion\Policies\System" /v EnableFirstLogonAnimation /t REG_DWORD /d 0 /f >nul
mkdir %QAOS%\InkstoneQA 2>nul
copy /y %~dp0guest-bootstrap-entry.cmd %QAOS%\InkstoneQA\bootstrap.cmd >nul
reg add "HKLM\INKSTONE_QA_OFFLINE\Microsoft\Windows\CurrentVersion\Run" /v InkstoneBootstrap /t REG_SZ /d "cmd.exe /c C:\InkstoneQA\bootstrap.cmd" /f >nul
reg unload HKLM\INKSTONE_QA_OFFLINE >nul
echo Guest-only autologon recovered>%~dp0repair-logon.done
wpeutil reboot
exit /b 0
:unloadsystem
reg unload HKLM\INKSTONE_QA_SYSTEM >nul
exit /b 5
'''.replace('__PASSWORD__',password)
entry='@echo off\r\nfor %%d in (C D E F G H I) do if exist %%d:\\INKSTONE-VM-ONLY.tag powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%%d:\\guest-bootstrap.ps1"\r\n'
E.register_namespace('','urn:schemas-microsoft-com:unattend');E.register_namespace('wcm','http://schemas.microsoft.com/WMIConfig/2002/State')
u=E.Element('{urn:schemas-microsoft-com:unattend}unattend')
def add(parent,tag,text=None,**attrs):
    element=E.SubElement(parent,'{urn:schemas-microsoft-com:unattend}'+tag,attrs)
    element.text=text;return element
settings=add(u,'settings',**{'pass':'windowsPE'})
component=add(settings,'component',name='Microsoft-Windows-Setup',processorArchitecture='amd64',publicKeyToken='31bf3856ad364e35',language='neutral',versionScope='nonSxS')
command=add(add(component,'RunSynchronous'),'RunSynchronousCommand',**{'{http://schemas.microsoft.com/WMIConfig/2002/State}action':'add'})
add(command,'Order','1');add(command,'Description','Recover disposable guest autologon')
add(command,'Path',r'cmd.exe /c for %d in (C D E F G H I) do @if exist %d:\INKSTONE-VM-ONLY.tag call %d:\guest-repair-logon.cmd')
with PyFatFS(str(work/'qa-media.img'),preserve_case=True) as fs:
    for name,data in [('guest-repair-logon.cmd',script.replace('\n','\r\n').encode('ascii')),('guest-bootstrap-entry.cmd',entry.encode('ascii')),('autounattend.xml',E.tostring(u,encoding='utf-8',xml_declaration=True))]:
        if fs.exists(name):fs.remove(name)
        with fs.openbin(name,'w') as output:output.write(data)
print('Prepared WinPE-only disposable guest autologon recovery; no host registry was accessed.')
