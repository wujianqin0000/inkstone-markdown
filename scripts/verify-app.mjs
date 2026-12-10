import {spawn} from 'node:child_process';
import path from 'node:path';
const fixture=process.argv[2]||'samples/综合验收.md';const out=process.argv[3]||'artifacts/positive';
const exe=path.resolve(process.env.INKSTONE_EXE||'artifacts/TestApp/Inkstone.exe');
const child=spawn(exe,['--verify',path.resolve(fixture),'--out',path.resolve(out)],{env:{...process.env,INKSTONE_DATA_DIR:path.resolve('.cache/test-profile-'+path.basename(out)),INKSTONE_DIAGNOSTICS:'1'},stdio:'inherit'});
const watchdog=setTimeout(()=>{child.kill();console.error('Verification timed out');},180000);
child.on('error',e=>{clearTimeout(watchdog);console.error(e);process.exit(1)});child.on('exit',code=>{clearTimeout(watchdog);console.log('Verification exit:',code);process.exit(code??1)});
