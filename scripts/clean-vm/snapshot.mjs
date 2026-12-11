import net from 'node:net';
import path from 'node:path';
import {access,readFile,writeFile} from 'node:fs/promises';
const control=JSON.parse(await readFile('artifacts/clean-vm/control-baseline.json','utf8'));
const relative='artifacts/clean-vm/windows-live.qcow2';
try{await access(relative);throw Error('Diagnostic snapshot already exists')}catch(error){if(error.code!=='ENOENT')throw error}
const target=path.join(control.alias,relative);
await new Promise((resolve,reject)=>{
 const socket=net.connect(control.port,'127.0.0.1');let buffer='';
 const timer=setTimeout(()=>{socket.destroy();reject(Error('QMP timed out'))},15000);
 socket.on('error',reject);
 socket.on('data',data=>{buffer+=data;let at;while((at=buffer.indexOf('\n'))>=0){const line=buffer.slice(0,at).trim();buffer=buffer.slice(at+1);if(!line)continue;const message=JSON.parse(line);
  if(message.QMP)socket.write('{"execute":"qmp_capabilities","id":"caps"}\n');
  else if(message.id==='caps')socket.write(JSON.stringify({execute:'blockdev-snapshot-sync',arguments:{device:'ide0-hd0','snapshot-file':target,format:'qcow2'},id:'snapshot'})+'\n');
  else if(message.id==='snapshot'){clearTimeout(timer);socket.destroy();if(message.error)reject(Error(JSON.stringify(message.error)));else resolve();}
 }});
});
control.activeDisk=relative;
await writeFile('artifacts/clean-vm/control-baseline.json',JSON.stringify(control,null,2));
await writeFile('artifacts/clean-vm/active-baseline.json',JSON.stringify({disk:relative,backing:'artifacts/clean-vm/windows-base.qcow2',nonce:control.nonce},null,2));
console.log('Created live diagnostic overlay; original guest disk is now immutable backing.');
