import {readFile,writeFile,mkdir,copyFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {spawnSync} from 'node:child_process';
import path from 'node:path';
const original='tools/pandoc/pandoc.exe',output='tools/pandoc-optimized/pandoc.exe';
const llvm=JSON.parse(await readFile('tools/llvm/receipt.json','utf8'));
const receipt=JSON.parse(await readFile('tools/downloads/pandoc-receipt.json','utf8'));
await mkdir(path.dirname(output),{recursive:true});
const result=spawnSync(path.join(llvm.bin,'llvm-strip.exe'),['--strip-all','-o',output,original],{stdio:'inherit',windowsHide:true});
if(result.status!==0)throw Error('Pandoc symbol stripping failed');
function pe(bytes){
 const offset=bytes.readUInt32LE(60),optional=offset+24;
 if(bytes.toString('ascii',offset,offset+4)!=='PE\0\0'||bytes.readUInt16LE(offset+4)!==0x8664)throw Error('Expected x64 PE');
 const symbols=bytes.readUInt32LE(offset+12),strings=symbols+bytes.readUInt32LE(offset+16)*18;
 const table=optional+bytes.readUInt16LE(offset+20),sections=[];
 const debugRva=bytes.readUInt32LE(optional+112+6*8),debugSize=bytes.readUInt32LE(optional+116+6*8);
 for(let i=0;i<bytes.readUInt16LE(offset+6);i++){
  const p=table+i*40;let name=bytes.toString('ascii',p,p+8).replaceAll('\0','');
  if(name.startsWith('/')){const start=strings+Number(name.slice(1));name=bytes.toString('ascii',start,bytes.indexOf(0,start));}
  if(name.startsWith('.debug'))continue;
  const raw=bytes.readUInt32LE(p+20),size=bytes.readUInt32LE(p+16);
  const rva=bytes.readUInt32LE(p+12),data=Buffer.from(bytes.subarray(raw,raw+size));
  // File offsets in the debug directory change when LLVM compacts PE headers.
  // Check them against the same RVA, then normalize only that debug metadata.
  if(debugRva>=rva&&debugRva+debugSize<=rva+size){
   if(debugSize%28!==0)throw Error('Unexpected PE debug directory');
   for(let d=debugRva-rva;d<debugRva-rva+debugSize;d+=28){
    const targetRva=data.readUInt32LE(d+20),fileOffset=data.readUInt32LE(d+24);
    if(fileOffset!==raw+targetRva-rva)throw Error('Unexpected debug pointer');
    data.writeUInt32LE(targetRva,d+24);
   }
  }
  sections.push({name,rva,virtualSize:bytes.readUInt32LE(p+8),flags:bytes.readUInt32LE(p+36),size,sha256:createHash('sha256').update(data).digest('hex')});
 }
 return {entryPoint:bytes.readUInt32LE(optional+16),imageBase:bytes.readBigUInt64LE(optional+24).toString(),directories:bytes.subarray(optional+112,optional+112+16*8).toString('hex'),sections};
}
const before=await readFile(original),after=await readFile(output);
await writeFile('artifacts/pandoc-pe-comparison.json',JSON.stringify({before:pe(before),after:pe(after)},null,2));
if(JSON.stringify(pe(before))!==JSON.stringify(pe(after)))throw Error('Pandoc executable code/data changed; refusing optimized component');
const version=exe=>spawnSync(exe,['--version'],{encoding:'utf8',windowsHide:true});
const a=version(original),b=version(output);
if(a.status!==0||b.status!==0||a.stdout!==b.stdout||a.stderr!==b.stderr)throw Error('Pandoc capability/version mismatch');
await copyFile('tools/pandoc/COPYRIGHT.txt','tools/pandoc-optimized/COPYRIGHT.txt');
await writeFile('tools/pandoc-optimized/BUILD-NOTES.txt',`Pandoc ${receipt.version}; upstream source and executable release: ${receipt.url}\nOnly debug sections and COFF symbols were removed using llvm-strip --strip-all.\nExecutable code, runtime data, imports, relocations and resources were verified byte-for-byte unchanged.\nReproduction scripts: scripts/fetch-llvm.mjs and scripts/optimize-pandoc.mjs.\n`);
await writeFile('tools/pandoc-optimized/receipt.json',JSON.stringify({version:receipt.version,originalBytes:before.length,optimizedBytes:after.length,originalSha256:createHash('sha256').update(before).digest('hex'),optimizedSha256:createHash('sha256').update(after).digest('hex'),runtimeSectionsUnchanged:true,sections:pe(after).sections},null,2));
console.log(`Pandoc code/data unchanged: ${before.length} -> ${after.length} bytes`);
