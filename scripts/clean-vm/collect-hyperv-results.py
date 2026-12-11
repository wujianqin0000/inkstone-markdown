"""Collect the owned Hyper-V guest's FAT data disk only after verified shutdown."""
import argparse,datetime,json,shutil,subprocess,sys
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2];sys.path.insert(0,str(ROOT/'.cache/vm-python'))
from pyfatfs.PyFatFS import PyFatFS
parser=argparse.ArgumentParser();parser.add_argument('phase',choices=['baseline','test']);parser.add_argument('--allow-failed',action='store_true');args=parser.parse_args()
work=ROOT/'artifacts/clean-vm';state=json.loads((work/'hyperv-Status.json').read_text(encoding='utf-8-sig'));machine=json.loads((work/'hyperv-machine.json').read_text(encoding='utf-8-sig'))
assert state['status']=='ok' and state['state']=='Off' and state['vmId']==machine['id']
stamp=datetime.datetime.fromisoformat(state['completedAt']);assert (datetime.datetime.now(datetime.timezone.utc)-stamp).total_seconds()<120,'Refresh powered-off VM status first'
assert state['networkAdapters']==0 and any(Path(d['Path'])==work/'qa-hyperv.vhdx' for d in state['disks'])
alias=Path(json.loads((work/'alias.json').read_text(encoding='utf8'))['alias']);raw=work/f'collect-{args.phase}.raw'
if raw.exists():raise RuntimeError('Unexpected temporary collection file')
subprocess.run([str(alias/'tools/clean-vm/qemu/qemu-img.exe'),'convert','-f','vhdx','-O','raw',str(alias/'artifacts/clean-vm/qa-hyperv.vhdx'),str(alias/'artifacts/clean-vm'/raw.name)],check=True)
destination=work/f'evidence-{args.phase}';destination.mkdir(exist_ok=True)
try:
    with PyFatFS(str(raw),read_only=True,preserve_case=True,offset=1048576) as fs:
        if not fs.exists('Results'):raise RuntimeError('No actual guest results')
        def copy(folder,output):
            for item in fs.scandir(folder):
                source=folder+'/'+item.name;target=output/item.name
                if not target.resolve().is_relative_to(destination.resolve()):raise RuntimeError('Unexpected result path')
                if item.is_dir:target.mkdir(exist_ok=True);copy(source,target)
                else:
                    with fs.openbin(source,'r') as source_file,target.open('wb') as output_file:shutil.copyfileobj(source_file,output_file,1024*1024)
        copy('Results',destination)
finally:
    assert raw.resolve().parent==work.resolve();raw.unlink()
context=json.loads((work/'media/inputs.json').read_text(encoding='utf-8-sig'))
before_path=destination/'before.json';result_path=destination/'result.json'
if before_path.exists():
    before=json.loads(before_path.read_text(encoding='utf-8-sig'));print(json.dumps(before,ensure_ascii=True,indent=2))
    if not args.allow_failed:
        assert before['nonce']==context['nonce'] and not before['isAdministrator'] and before['activeNetworkInterfaces']==0
        assert not before['webview']['nativeAvailable'] and not before['webview']['registryInstalled'] and not before['webview']['runtimeFiles']
elif not args.allow_failed:raise RuntimeError('Guest runtime-absence evidence missing')
if result_path.exists():
    result=json.loads(result_path.read_text(encoding='utf-8-sig'));print(json.dumps(result,ensure_ascii=True,indent=2))
    if not args.allow_failed:assert result['status']=='passed',result.get('error')
elif args.phase=='test' and not args.allow_failed:raise RuntimeError('Actual guest test result missing')
if args.phase=='baseline' and not args.allow_failed:assert 'BASELINE_READY_NO_WEBVIEW2' in (destination/'guest.log').read_text(encoding='utf-8-sig')
print('Collected actual powered-off Hyper-V guest results:',destination)
