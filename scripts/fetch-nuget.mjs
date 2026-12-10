import {mkdir,writeFile} from 'node:fs/promises';
import {existsSync} from 'node:fs';
await mkdir('tools/nuget',{recursive:true});
for (const [id,version] of [['microsoft.web.webview2','1.0.4370.26'],['microsoft.netcore.app.runtime.win-x64','10.0.9'],['microsoft.windowsdesktop.app.runtime.win-x64','10.0.9'],['microsoft.aspnetcore.app.runtime.win-x64','10.0.9'],['microsoft.netcore.app.host.win-x64','10.0.9']]) {
 const url=`https://api.nuget.org/v3-flatcontainer/${id}/${version}/${id}.${version}.nupkg`;
 if(existsSync(`tools/nuget/${id}.${version}.nupkg`)){console.log(id,'cached');continue;}
 const r=await fetch(url);if(!r.ok)throw Error(`${id}: ${r.status}`);
 const data=Buffer.from(await r.arrayBuffer());await writeFile(`tools/nuget/${id}.${version}.nupkg`,data);console.log(id,data.length);
}
