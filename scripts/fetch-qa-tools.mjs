import {mkdir,writeFile} from 'node:fs/promises';
import {createWriteStream,existsSync} from 'node:fs';
import {Readable} from 'node:stream';
import {pipeline} from 'node:stream/promises';
await mkdir('tools/qa-downloads',{recursive:true});
const base='https://download.documentfoundation.org/libreoffice/stable/26.8.3/win/x86_64/';
const html=await fetch(base).then(r=>{if(!r.ok)throw Error('LO directory '+r.status);return r.text()});
const names=[...html.matchAll(/href="([^"]+\.msi)"/g)].map(m=>m[1]).filter(n=>!n.includes('helppack'));
const name=names.find(n=>/^LibreOffice_.*Win_x86-64\.msi$/.test(n));if(!name)throw Error('LO MSI not found: '+names.join(','));
const file='tools/qa-downloads/'+name;
if(!existsSync(file)){const r=await fetch(base+name);if(!r.ok)throw Error('LO download '+r.status);console.log('Downloading QA renderer',name);await pipeline(Readable.fromWeb(r.body),createWriteStream(file));}
const release=await fetch('https://api.github.com/repos/activescott/lessmsi/releases/latest').then(r=>r.json());
const asset=release.assets.find(a=>a.name.endsWith('.zip'));if(!asset)throw Error('lessmsi ZIP unavailable');
if(!existsSync('tools/qa-downloads/lessmsi.zip')){const r=await fetch(asset.browser_download_url);if(!r.ok)throw Error('lessmsi download '+r.status);await writeFile('tools/qa-downloads/lessmsi.zip',Buffer.from(await r.arrayBuffer()));}
console.log('QA downloads ready:',file,asset.name);
