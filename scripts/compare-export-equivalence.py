import argparse, hashlib, json, re, subprocess, zipfile
from pathlib import Path
import xml.etree.ElementTree as ET
from PIL import Image, ImageChops

def xml(data, core=False):
    root=ET.fromstring(data)
    if core:
        for element in list(root):
            if element.tag.rsplit('}',1)[-1] in ('created','modified'):
                root.remove(element)
    for element in root.iter():
        if element.tag.rsplit('}',1)[-1]=='cNvPr' and 'descr' in element.attrib:
            element.attrib['descr']=re.sub(r'(?i)^.*[/\\]Export[/\\][0-9a-f]{32}[/\\]', '<temporary-export>/', element.attrib['descr'])
    return ET.canonicalize(ET.tostring(root,encoding='unicode'))

def docx_equal(before,after):
    checks=[]
    with zipfile.ZipFile(before) as a,zipfile.ZipFile(after) as b:
        names=sorted(a.namelist())
        if names!=sorted(b.namelist()):raise AssertionError('DOCX package entries differ')
        for name in names:
            x,y=a.read(name),b.read(name)
            if name.endswith(('.xml','.rels')):
                x,y=xml(x,name=='docProps/core.xml'),xml(y,name=='docProps/core.xml')
            if x!=y:raise AssertionError('DOCX entry differs: '+name)
            checks.append(name)
    return {'entries':len(checks),'xmlAndMediaIdentical':True,'ignored':'creation/modification timestamps and temporary export directory prefixes only'}

def pdf_equal(before,after,folder,label):
    images=[]
    for source,prefix in [(before,'before'),(after,'after')]:
        target=folder/(label+'-'+prefix);target.parent.mkdir(parents=True,exist_ok=True)
        for prior in folder.glob(target.name+'-*.png'):prior.unlink()
        subprocess.run(['pdftoppm','-r','110','-png',str(source),str(target)],check=True,stdout=subprocess.DEVNULL)
        images.append(sorted(folder.glob(target.name+'-*.png')))
    if not images[0] or len(images[0])!=len(images[1]):raise AssertionError('PDF page count differs: '+label)
    for a,b in zip(*images):
        x,y=Image.open(a).convert('RGB'),Image.open(b).convert('RGB')
        if x.size!=y.size or ImageChops.difference(x,y).getbbox():raise AssertionError('PDF pixels differ: '+str(b))
    return {'pages':len(images[0]),'pixelsIdentical':True}

if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('baseline',nargs='?');parser.add_argument('candidate',nargs='?');parser.add_argument('--out',default='artifacts/export-equivalence');parser.add_argument('--pandoc-suite',action='store_true')
    args=parser.parse_args()
    if args.pandoc_suite:
        folder=Path('artifacts/pandoc-equivalence');results={}
        for original in sorted(folder.glob('*-original.docx')):
            results[original.stem]=docx_equal(original,original.with_name(original.name.replace('-original','-optimized')))
        if len(results)!=3:raise AssertionError('Expected all three successful Word conversion fixtures')
        failures=[json.loads((folder/('3-'+label+'.diagnostics.json')).read_text(encoding='utf8')) for label in ['original','optimized']]
        if failures[0]!=failures[1] or failures[0]['status']==0:raise AssertionError('Invalid resource fixture diagnostics differ')
        results['invalid-resource-diagnostics']={'identical':True,'exitStatus':failures[0]['status']}
        (folder/'docx-equivalence.json').write_text(json.dumps({'status':'passed','fixtures':results},indent=2),encoding='utf8');print(json.dumps(results,indent=2));raise SystemExit(0)
    if not args.baseline or not args.candidate:parser.error('baseline and candidate are required')
    a,b,out=Path(args.baseline),Path(args.candidate),Path(args.out);out.mkdir(parents=True,exist_ok=True)
    result={'status':'passed','word':docx_equal(a/'document.docx',b/'document.docx')}
    if (a/'document.html').read_bytes()!=(b/'document.html').read_bytes():raise AssertionError('Offline HTML differs')
    result['html']='byte-for-byte identical'
    for name in ['document.pdf','document-landscape.pdf']:result[name]=pdf_equal(a/name,b/name,out,name[:-4])
    (out/'report.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf8');print(json.dumps(result,ensure_ascii=False,indent=2))
