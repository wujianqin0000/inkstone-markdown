import {readFile,readdir,writeFile} from 'node:fs/promises';
import path from 'node:path';
const chunks=[];
async function visit(dir){for(const entry of await readdir(dir,{withFileTypes:true})){
 if(!entry.isDirectory()||entry.name.startsWith('.'))continue;
 const full=path.join(dir,entry.name);if(entry.name.startsWith('@')){await visit(full);continue;}
 try{
  const pkg=JSON.parse(await readFile(path.join(full,'package.json'),'utf8'));
  chunks.push(`\n===== ${pkg.name} ${pkg.version} (${typeof pkg.license==='string'?pkg.license:JSON.stringify(pkg.license)}) =====\n`);
  const files=await readdir(full);
  for(const name of files.filter(n=>/^(license|licence|copying|copyright|notice)(\.|$)/i.test(n)))try{chunks.push(await readFile(path.join(full,name),'utf8'));}catch{}
  if(files.includes('node_modules'))await visit(path.join(full,'node_modules'));
 }catch{}
}}
await visit('node_modules');
try{chunks.push(await readFile('node_modules/katex/dist/fonts/KaTeX_Main-Regular.woff2','utf8').then(()=>readFile('node_modules/katex/LICENSE','utf8')));}catch{}
await writeFile('src/Inkstone/Web/third-party-licenses.txt',chunks.join('\n'));
console.log('Dependency license notices generated.');
