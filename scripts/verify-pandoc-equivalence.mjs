import {spawnSync} from 'node:child_process';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import path from 'node:path';
const root=path.resolve('artifacts/pandoc-equivalence');await mkdir(root,{recursive:true});
const original=path.resolve('tools/pandoc/pandoc.exe'),optimized=path.resolve('tools/pandoc-optimized/pandoc.exe'),checks=[];
function run(exe,args,input){const result=spawnSync(exe,args,{input,encoding:'utf8',windowsHide:true,maxBuffer:32*1024*1024,timeout:90000});if(result.error)throw result.error;return result;}
function equal(a,b,label){if(a.status!==b.status||a.stdout!==b.stdout||a.stderr!==b.stderr)throw Error(label+' differs');checks.push(label);console.log('PASS',label);}
for(const args of [['--version'],['--list-input-formats'],['--list-output-formats'],['--list-extensions=markdown'],['--list-highlight-languages']])equal(run(original,args),run(optimized,args),args.join(' '));
const extra=String.raw`# 扩展回归 Unicode 😀 é العربية

> 引用 **粗体** 与 *斜体* 和 ~~删除线~~。

1. 外层
   - 内层列表
   - [x] 已完成任务

| 对齐 | 数值 |
| :-- | --: |
| 中文与转义 \| | 42 |

[带标题链接](https://example.com "说明") 与脚注[^one]。

[^one]: 脚注内容，保留可编辑结构。

公式：$a_i^2+\frac{1}{1+x}$，$\sqrt[n]{x}$，$\lim_{x\to0}\frac{\sin x}{x}=1$。

$$\begin{pmatrix}a&b\\c&d\end{pmatrix}\quad\sum_{i=1}^{n} i\quad\int_0^1 x^2 dx$$

\`\`\`javascript
const 中文 = '<tag>';
\`\`\`

结尾 EQUIVALENCE_END
`.replaceAll('\\`','`');
await writeFile(path.join(root,'extended.md'),extra);
const fixtures=['samples/综合验收.md','samples/欢迎使用.md','samples/异常提示验收.md',path.join(root,'extended.md')];
for(let i=0;i<fixtures.length;i++){
 const source=await readFile(fixtures[i],'utf8');
 const args=['--from=markdown+tex_math_dollars+tex_math_single_backslash+pipe_tables+strikeout+task_lists-raw_html-raw_tex','--to=json'];
 const a=run(original,args,source),b=run(optimized,args,source);equal(a,b,`fixture ${i+1} Markdown AST and warnings`);
 for(const [exe,label] of [[original,'original'],[optimized,'optimized']]){
  const file=path.join(root,`${i+1}-${label}.docx`);
  const output=run(exe,['--from=json','--to=docx','--standalone','--resource-path='+path.resolve('samples'),'--output='+file],a.stdout);
  if(i!==2&&output.status!==0)throw Error('Positive Word fixture conversion failed: '+fixtures[i]);
  await writeFile(path.join(root,`${i+1}-${label}.diagnostics.json`),JSON.stringify({status:output.status,stdout:output.stdout,stderr:output.stderr}));
 }
 const x=await readFile(path.join(root,`${i+1}-original.diagnostics.json`),'utf8'),y=await readFile(path.join(root,`${i+1}-optimized.diagnostics.json`),'utf8');
 if(x!==y)throw Error('Word conversion diagnostics differ');checks.push(`fixture ${i+1} Word conversion diagnostics`);
}
await writeFile(path.join(root,'report.json'),JSON.stringify({status:'passed',checks},null,2));
console.log(checks.length,'Pandoc equivalence checks passed.');
