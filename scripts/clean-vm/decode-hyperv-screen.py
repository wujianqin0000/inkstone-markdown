from pathlib import Path
from PIL import Image
work=Path(__file__).resolve().parents[2]/'artifacts/clean-vm'
data=(work/'hyperv-screen.rgb565').read_bytes()
assert len(data) in (1024*768*2,1024*768*2+4)
if len(data)==1024*768*2+4:data=data[4:]
Image.frombytes('RGB',(1024,768),data,'raw','BGR;16').save(work/'hyperv-screen.png')
