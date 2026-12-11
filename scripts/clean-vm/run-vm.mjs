import {spawn,spawnSync} from 'node:child_process';
import {readFile,writeFile,access,stat,mkdir} from 'node:fs/promises';
import {createWriteStream} from 'node:fs';
import net from 'node:net';
import path from 'node:path';
const phase=process.argv[2];if(!['baseline','test'].includes(phase))throw Error('Use baseline or test');
const {alias}=JSON.parse(await readFile('artifacts/clean-vm/alias.json','utf8'));
const context=JSON.parse((await readFile('artifacts/clean-vm/media/inputs.json','utf8')).replace(/^\uFEFF/,''));
const iso=JSON.parse(await readFile('tools/clean-vm/windows-iso-receipt.json','utf8'));
if(iso.verification!=='matched Microsoft published SHA-256')throw Error('ISO verification missing');
const exists=async file=>{try{await access(file);return true}catch{return false}};
const activeBaseline=await exists('artifacts/clean-vm/active-baseline.json')?JSON.parse(await readFile('artifacts/clean-vm/active-baseline.json','utf8')):null;
if(activeBaseline&&activeBaseline.nonce!==context.nonce)throw Error('Active baseline identity mismatch');
const baseName=activeBaseline?path.basename(activeBaseline.disk):'windows-base.qcow2';
if(!/^windows-[a-z-]+\.qcow2$/.test(baseName))throw Error('Invalid baseline path');
const filename=phase==='baseline'?baseName:'offline-run.qcow2',disk='artifacts/clean-vm/'+filename;
const diskExists=await exists(disk);if(diskExists&&!process.argv.includes('--resume'))throw Error('Refusing to overwrite existing VM disk: '+disk);
const qemuFolder=process.env.INKSTONE_QA_ENGINE||'qemu';
if(!['qemu','qemu-9'].includes(qemuFolder))throw Error('Unsupported portable engine');
const qemuRoot='tools/clean-vm/'+qemuFolder;
const imageTool=path.join(alias,qemuRoot,'qemu-img.exe');
const imageArgs=phase==='baseline'?['create','-f','qcow2',filename,'50G']:['create','-f','qcow2','-F','qcow2','-b',baseName,filename];
if(!diskExists){const created=spawnSync(imageTool,imageArgs,{cwd:path.join(alias,'artifacts/clean-vm'),encoding:'utf8',windowsHide:true});if(created.status!==0)throw Error('Virtual disk creation failed: '+created.stderr);}
const listener=net.createServer();await new Promise(resolve=>listener.listen(0,'127.0.0.1',resolve));const port=listener.address().port;await new Promise(resolve=>listener.close(resolve));
const serial=`artifacts/clean-vm/${phase}-serial.log`,log=createWriteStream(`artifacts/clean-vm/${phase}-qemu.log`);
const accelerator=process.env.INKSTONE_QA_ACCEL||'whpx';const cpu=process.env.INKSTONE_QA_CPU||'Nehalem';
const cores=process.env.INKSTONE_QA_CORES||'4',visible=process.argv.includes('--visible');
const args=['-L',qemuRoot+'/share','-accel',accelerator,'-machine',accelerator==='whpx'?'q35,kernel-irqchip=off':'q35','-cpu',cpu,'-smp',cores,'-m','6144','-nic','none','-display',visible?'gtk':'none','-name','Inkstone Offline QA','-vga','std','-no-reboot','-boot',phase==='baseline'&&!process.argv.includes('--disk-boot')?'order=c,once=d,menu=off':'order=c,menu=off',
 '-drive',`file=${disk},format=qcow2,if=ide,index=0`,
 '-drive',`file=${iso.file},format=raw,if=ide,index=2,media=cdrom,readonly=on`,
 '-device','qemu-xhci,id=xhci','-device','usb-tablet','-device','usb-kbd','-drive','file=artifacts/clean-vm/qa-media.img,format=raw,if=none,id=qa_usb','-device','usb-storage,drive=qa_usb,removable=on',
 '-serial',`file:${serial}`,'-qmp',`tcp:127.0.0.1:${port},server=on,wait=off`,'-rtc','base=localtime,clock=host',
 '-smbios',`type=1,manufacturer=Inkstone QA,product=Clean Offline Windows,serial=${context.nonce}`];
const child=spawn(path.join(alias,qemuRoot,'qemu-system-x86_64.exe'),args,{cwd:alias,windowsHide:!visible,stdio:['ignore','pipe','pipe']});
child.stdout.pipe(log);child.stderr.pipe(log);
await writeFile(`artifacts/clean-vm/control-${phase}.json`,JSON.stringify({phase,pid:child.pid,port,disk,alias,args,network:'no NIC configured',nonce:context.nonce},null,2));
console.log('Started isolated Windows VM:',phase,'PID',child.pid,'network: no NIC');
let lastSerial='';const started=Date.now();
const interval=setInterval(async()=>{try{const text=await readFile(serial,'utf8');if(text!==lastSerial){const delta=text.slice(lastSerial.length);if(delta.trim())console.log(delta.trim());lastSerial=text;}else console.log('VM running',phase,Math.round((Date.now()-started)/1000),'seconds');}catch{}},15000);
const timer=setTimeout(()=>{console.error('VM test timed out');child.kill();process.exitCode=1},phase==='baseline'?2400000:900000);
child.on('error',error=>{console.error(error);clearTimeout(timer);clearInterval(interval);process.exitCode=1});
child.on('exit',async code=>{clearTimeout(timer);clearInterval(interval);log.end();try{const text=await readFile(serial,'utf8');if(text!==lastSerial)console.log(text.slice(lastSerial.length).trim());}catch{}console.log('VM exited',phase,code);process.exitCode=code===0?0:1;});
