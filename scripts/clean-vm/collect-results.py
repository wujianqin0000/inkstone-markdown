import argparse,ctypes,json,shutil,sys
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2];sys.path.insert(0,str(ROOT/'.cache/vm-python'))
from pyfatfs.PyFatFS import PyFatFS
parser=argparse.ArgumentParser();parser.add_argument('phase',choices=['baseline','test']);parser.add_argument('--allow-failed',action='store_true');args=parser.parse_args()
work=ROOT/'artifacts/clean-vm';control=json.loads((work/f'control-{args.phase}.json').read_text(encoding='utf8'))
kernel=ctypes.windll.kernel32;kernel.OpenProcess.restype=ctypes.c_void_p;handle=kernel.OpenProcess(0x1000,False,control['pid'])
if handle:
    code=ctypes.c_ulong();kernel.GetExitCodeProcess.argtypes=[ctypes.c_void_p,ctypes.POINTER(ctypes.c_ulong)];kernel.CloseHandle.argtypes=[ctypes.c_void_p]
    try:
        if kernel.GetExitCodeProcess(handle,ctypes.byref(code)) and code.value==259:raise RuntimeError('VM must be shut down before reading the USB filesystem')
    finally:kernel.CloseHandle(handle)
destination=work/f'evidence-{args.phase}';destination.mkdir(exist_ok=True)
with PyFatFS(str(work/'qa-media.img'),read_only=True,preserve_case=True) as fs:
    if not fs.exists('Results'):raise RuntimeError('Guest did not write QA results')
    def copy(folder,output):
        for entry in fs.scandir(folder):
            source=folder+'/'+entry.name;target=output/entry.name
            if not str(target.resolve()).startswith(str(destination.resolve())+'\\'):raise RuntimeError('Invalid guest result path')
            if entry.is_dir:target.mkdir(exist_ok=True);copy(source,target)
            else:
                with fs.openbin(source,'r') as stream,target.open('wb') as result:shutil.copyfileobj(stream,result,1024*1024)
    copy('Results',destination)
before_path=destination/'before.json'
if not before_path.exists() and not args.allow_failed:
    raise RuntimeError('Guest runtime-absence evidence is missing')
if before_path.exists():
    before=json.loads(before_path.read_text(encoding='utf-8-sig'))
    print(json.dumps(before,ensure_ascii=True,indent=2))
    if not args.allow_failed:
        assert before['nonce']==control['nonce']
        assert not before['webview']['registryInstalled'] and not before['webview']['nativeAvailable'] and not before['webview']['runtimeFiles']
        assert not before['isAdministrator'] and before['activeNetworkInterfaces']==0
result_path=destination/'result.json'
if result_path.exists():
    result=json.loads(result_path.read_text(encoding='utf-8-sig'));print(json.dumps(result,ensure_ascii=True,indent=2))
    if not args.allow_failed:assert result['status']=='passed',result.get('error')
elif args.phase=='test' and not args.allow_failed:raise RuntimeError('Guest test result missing')
if args.phase=='baseline' and not args.allow_failed:
    assert 'BASELINE_READY_NO_WEBVIEW2' in (destination/'guest.log').read_text(encoding='utf-8-sig')
print('Collected closed-VM evidence:',destination)
