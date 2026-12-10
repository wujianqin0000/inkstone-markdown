import {createWriteStream,existsSync} from 'node:fs';
import {mkdir,readFile,writeFile,stat} from 'node:fs/promises';
import {Readable} from 'node:stream';
import {pipeline} from 'node:stream/promises';
import {createHash} from 'node:crypto';
const file='tools/downloads/MicrosoftEdgeWebView2RuntimeInstallerX64.exe';
await mkdir('tools/downloads',{recursive:true});
if(!existsSync(file)||(await stat(file)).size<100000000){
 const r=await fetch('https://go.microsoft.com/fwlink/?linkid=2124701');if(!r.ok)throw Error('WebView2 download '+r.status);
 console.log('Downloading Microsoft WebView2 offline installer...');await pipeline(Readable.fromWeb(r.body),createWriteStream(file));
}
const bytes=await readFile(file);const sha256=createHash('sha256').update(bytes).digest('hex');
await writeFile('tools/downloads/webview2-receipt.json',JSON.stringify({url:'https://go.microsoft.com/fwlink/?linkid=2124701',sha256,bytes:bytes.length},null,2));
console.log('WebView2 offline installer:',bytes.length,'bytes',sha256);
