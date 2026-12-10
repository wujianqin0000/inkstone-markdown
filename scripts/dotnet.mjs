import {spawn} from 'node:child_process';
import {mkdirSync} from 'node:fs';
import path from 'node:path';
// Keep build credentials/config/cache inside this checkout, independent of user NuGet settings.
const cache=path.resolve('.cache');mkdirSync(path.join(cache,'roaming','NuGet'),{recursive:true});
const env={...process.env,DOTNET_CLI_HOME:path.join(cache,'dotnet'),NUGET_PACKAGES:path.join(cache,'nuget'),APPDATA:path.join(cache,'roaming'),DOTNET_CLI_TELEMETRY_OPTOUT:'1',DOTNET_SKIP_FIRST_TIME_EXPERIENCE:'1',DOTNET_GENERATE_ASPNET_CERTIFICATE:'false'};
const child=spawn('dotnet',process.argv.slice(2),{env,stdio:'inherit',windowsHide:true});
child.on('error',e=>{console.error(e);process.exit(1)});child.on('exit',code=>process.exit(code??1));
