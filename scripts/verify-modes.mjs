import {spawn} from 'node:child_process';
import path from 'node:path';
const executable=path.resolve(process.argv[2]||'artifacts/ModePreview/Inkstone.exe');
const output=path.resolve(process.argv[3]||'artifacts/mode-checks');
const child=spawn(executable,['--verify-modes','--out',output],{stdio:'inherit',env:{...process.env,INKSTONE_DATA_DIR:path.resolve('.cache/mode-verification-profile')}});
const timer=setTimeout(()=>{child.kill();console.error('Mode verification timed out')},150000);
child.on('error',e=>{clearTimeout(timer);console.error(e);process.exit(1)});
child.on('exit',code=>{clearTimeout(timer);console.log('Mode verification exit:',code);process.exit(code??1)});
