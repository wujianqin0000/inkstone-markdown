import {build} from 'esbuild';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import path from 'node:path';
const out='src/Inkstone/Web';
await mkdir(out,{recursive:true});
await build({entryPoints:['web/renderer.js'],bundle:true,minify:true,format:'iife',target:'chrome120',outfile:out+'/renderer.js',legalComments:'eof'});
await build({entryPoints:['web/parser.js'],bundle:true,minify:true,format:'iife',target:'chrome120',outfile:out+'/parser.js',legalComments:'eof'});
let katex=await readFile('node_modules/katex/dist/katex.min.css','utf8');
const urls=[...katex.matchAll(/url\(([^)]+)\)/g)].map(m=>m[1]);
for(const url of new Set(urls)){
 const name=url.replace(/["']/g,''); const bytes=await readFile(path.join('node_modules/katex/dist',name));
 const ext=path.extname(name).slice(1); const mime=ext==='ttf'?'font/ttf':`font/${ext}`;
 katex=katex.split(`url(${url})`).join(`url(data:${mime};base64,${bytes.toString('base64')})`);
}
const css=[katex,await readFile('node_modules/highlight.js/styles/github.css','utf8'),await readFile('web/article.css','utf8')].join('\n');
await writeFile(out+'/article.css',css);
await writeFile(out+'/index.html','<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta http-equiv="Content-Security-Policy" content="default-src \'none\'; script-src \'self\'; worker-src \'self\'; style-src \'self\' \'unsafe-inline\'; img-src data: blob:; font-src data:; connect-src \'none\';"><link rel="stylesheet" href="article.css"></head><body><article class="markdown-body" id="content"></article><script src="renderer.js"></script></body></html>');
console.log('Web assets built (all fonts embedded).');
