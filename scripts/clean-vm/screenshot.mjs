import {readFile} from 'node:fs/promises';
import net from 'node:net';
const phase=process.argv[2]||'baseline';const {port}=JSON.parse(await readFile(`artifacts/clean-vm/control-${phase}.json`,'utf8'));
const socket=net.connect(port,'127.0.0.1');let buffer='',step=0;
const timer=setTimeout(()=>{socket.destroy();throw Error('QMP screenshot timed out')},10000);
socket.on('data',data=>{buffer+=data.toString();let newline;while((newline=buffer.indexOf('\n'))>=0){const line=buffer.slice(0,newline).trim();buffer=buffer.slice(newline+1);if(!line)continue;const message=JSON.parse(line);
 if(message.QMP){socket.write('{"execute":"qmp_capabilities","id":"caps"}\n');}
 else if(message.id==='caps'){socket.write(JSON.stringify({execute:'screendump',arguments:{filename:`artifacts/clean-vm/${phase}-screen.ppm`},id:'screen'})+'\n');}
 else if(message.id==='screen'){clearTimeout(timer);socket.destroy();if(message.error)throw Error(JSON.stringify(message.error));console.log('Guest screenshot saved.');}
}});
