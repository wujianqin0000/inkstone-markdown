"""Wrap the existing guest-only FAT volume in a partitioned Hyper-V data disk."""
import argparse,json,re,shutil,struct,subprocess,sys
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2];work=ROOT/'artifacts/clean-vm'
alias=Path(json.loads((work/'alias.json').read_text(encoding='utf8'))['alias'])
parser=argparse.ArgumentParser();parser.add_argument('--refresh-unused',action='store_true');parser.add_argument('--output-name',default='qa-hyperv.vhdx');args=parser.parse_args()
if not re.fullmatch(r'qa-[a-z0-9-]+\.vhdx',args.output_name):raise RuntimeError('Unexpected output filename')
source=work/'qa-media.img';target=work/args.output_name;raw=work/(target.stem+'.raw')
if raw.exists():raise RuntimeError('Unexpected existing temporary raw disk')
if target.exists():
    if '--refresh-unused' not in sys.argv or (work/'hyperv-machine.json').exists():raise RuntimeError('Refusing to overwrite an existing Hyper-V QA disk')
    if target.resolve().parent!=work.resolve():raise RuntimeError('Unexpected QA disk path')
    target.unlink()
if any(work.glob('*.avhdx')):raise RuntimeError('Unexpected active Hyper-V checkpoint')
mbr=bytearray(512);sectors=source.stat().st_size//512
mbr[446:462]=struct.pack('<B3sB3sII',0,b'\xfe\xff\xff',0x0c,b'\xfe\xff\xff',2048,sectors)
mbr[510:512]=b'\x55\xaa'
with raw.open('wb') as output,source.open('rb') as input_file:
    output.write(mbr);output.seek(1024*1024);shutil.copyfileobj(input_file,output,1024*1024)
subprocess.run([str(alias/'tools/clean-vm/qemu/qemu-img.exe'),'convert','-f','raw','-O','vhdx','-o','subformat=dynamic',str(alias/'artifacts/clean-vm'/raw.name),str(alias/'artifacts/clean-vm'/target.name)],check=True)
raw.unlink()
print('Prepared partitioned Hyper-V QA disk; original USB and OS disks retained.')
