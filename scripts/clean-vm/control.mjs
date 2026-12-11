import {readFile} from 'node:fs/promises';
import net from 'node:net';
const phase=process.argv[2]||'baseline',command=process.argv[3]||'query-status';
if(!['query-status','query-block','system_powerdown','quit'].includes(command))throw Error('Unsupported control command');
const control=JSON.parse(await readFile(`artifacts/clean-vm/control-${phase}.json`,'utf8'));
const socket=net.connect(control.port,'127.0.0.1');let buffer='';
const timer=setTimeout(()=>{socket.destroy();console.error('QMP command timed out');process.exitCode=1},10000);
socket.on('error',error=>{clearTimeout(timer);console.error(error.message);process.exitCode=1});
socket.on('data',data=>{buffer+=data.toString();let newline;while((newline=buffer.indexOf('\n'))>=0){const line=buffer.slice(0,newline).trim();buffer=buffer.slice(newline+1);if(!line)continue;const m=JSON.parse(line);if(m.QMP)socket.write('{"execute":"qmp_capabilities","id":"caps"}\n');else if(m.id==='caps')socket.write(JSON.stringify({execute:command,id:'command'})+'\n');else if(m.id==='command'){clearTimeout(timer);console.log(JSON.stringify(m));socket.destroy();}}});
