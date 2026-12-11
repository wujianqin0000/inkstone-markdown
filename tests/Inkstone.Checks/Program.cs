using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inkstone;

var directory = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/service-checks");
Directory.CreateDirectory(directory); Environment.SetEnvironmentVariable("INKSTONE_DATA_DIR", Path.Combine(directory, "profile"));
var results = new List<string>();
void Assert(bool condition, string name) { if (!condition) throw new Exception("FAILED: " + name); results.Add(name); Console.WriteLine("PASS " + name); }
async Task Reject(Func<Task> action, string name) { try { await action(); } catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException or ArgumentException) { Assert(true, name); return; } throw new Exception("FAILED: " + name); }
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var savedSettings=Path.Combine(Paths.UserData,"settings.json");if(File.Exists(savedSettings))File.Delete(savedSettings);
Assert(UpdateService.ReadSource()==UpdateService.DefaultSource,"fresh install uses official GitHub update source");
await UpdateService.SaveSourceAsync("");Assert(UpdateService.ReadSource()=="","explicitly cleared update source stays empty");
foreach (var item in new (string Name, Encoding Encoding)[] { ("UTF8",new UTF8Encoding(false,true)),("UTF8-BOM",new UTF8Encoding(true,true)),("UTF16",new UnicodeEncoding(false,true,true)),("GBK",Encoding.GetEncoding(936)) }) {
    var file=Path.Combine(directory,"中文 路径 "+item.Name+".md");var text="# 中文标题\r\n保存测试 ABC 123\r\n";
    await File.WriteAllTextAsync(file,text,item.Encoding);var before=await File.ReadAllBytesAsync(file);var doc=await DocumentFiles.ReadAsync(file);await DocumentFiles.WriteAtomicAsync(file,doc.Text,doc.Encoding);var after=await File.ReadAllBytesAsync(file);
    Assert(before.SequenceEqual(after),"encoding roundtrip "+item.Name);
}
var payload=Encoding.ASCII.GetBytes("MZ_INKSTONE_VERIFIED_TEST_PACKAGE");var sha=Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
var zipPayload=Encoding.ASCII.GetBytes("PK_INKSTONE_VERIFIED_INCREMENTAL_PACKAGE");var zipSha=Convert.ToHexString(SHA256.HashData(zipPayload)).ToLowerInvariant();
var newVersion=$"{UpdateService.CurrentVersion.Major}.{UpdateService.CurrentVersion.Minor}.{UpdateService.CurrentVersion.Build+1}";
using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;var origin=$"http://127.0.0.1:{port}";
using var stop=new CancellationTokenSource();
var server=Task.Run(async()=>{
 while(!stop.IsCancellationRequested){
  TcpClient client;try{client=await listener.AcceptTcpClientAsync(stop.Token);}catch(OperationCanceledException){break;}
  _=Task.Run(async()=>{using(client){try{
   await using var stream=client.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,false,4096,true);var first=await reader.ReadLineAsync()??"";string? line;while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync())){}
   var route=first.Split(' ').ElementAtOrDefault(1)??"/";byte[] data;
   if(route=="/setup.exe")data=payload;
   else if(route=="/incremental.zip")data=zipPayload;
   else if(route=="/incremental.json"||route=="/incremental-invalid.json")data=JsonSerializer.SerializeToUtf8Bytes(new{version=newVersion,downloadUrl=origin+"/setup.exe",sha256=sha,notes="增量测试",incremental=new[]{new{fromVersion=UpdateService.CurrentVersion.ToString(3),downloadUrl=route=="/incremental-invalid.json"?"http://example.com/insecure.zip":origin+"/incremental.zip",sha256=zipSha,runtimeFingerprint=sha,bytes=zipPayload.Length}}});
   else if(route=="/malformed.json")data=Encoding.UTF8.GetBytes("{bad}");
   else if(route=="/image.png")data=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1ioAAAAASUVORK5CYII=");
   else {var version=route=="/same.json"?UpdateService.CurrentVersion.ToString(3):newVersion;var hash=route=="/bad-hash.json"?new string('0',64):sha;data=JsonSerializer.SerializeToUtf8Bytes(new{version,downloadUrl=origin+"/setup.exe",sha256=hash,notes="测试更新"});}
   var type=route=="/image.png"?"image/png":"application/octet-stream";var headers=Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n");await stream.WriteAsync(headers);await stream.WriteAsync(data);
  }catch{}}});
 }
});
using var updates=new UpdateService();
await UpdateService.SaveSourceAsync(origin+"/update.json");Assert(UpdateService.ReadSource()==origin+"/update.json","update source persists");
var same=await updates.CheckAsync(origin+"/same.json");Assert(!UpdateService.IsNewer(same),"same version is not offered");
var available=await updates.CheckAsync(origin+"/update.json");Assert(UpdateService.IsNewer(available),"new version detected");
var startup = new StartupUpdateChecker(updates);
Assert((await startup.CheckOnceAsync())?.Version==newVersion,"startup detects a newer release from the configured source");
Assert(await startup.CheckOnceAsync() is null,"startup checks at most once per launch");
await UpdateService.SaveSourceAsync(origin+"/same.json");
Assert(await new StartupUpdateChecker(updates).CheckOnceAsync() is null,"startup stays quiet for the current release");
await UpdateService.SaveSourceAsync("");
Assert(await new StartupUpdateChecker(updates).CheckOnceAsync() is null,"startup respects a disabled update source");
await UpdateService.SaveSourceAsync(origin+"/malformed.json");
Assert(await new StartupUpdateChecker(updates).CheckOnceAsync() is null,"startup ignores malformed update data without interrupting reading");
using(var startupCancelled=new CancellationTokenSource()){
 startupCancelled.Cancel();await UpdateService.SaveSourceAsync(origin+"/update.json");
 Assert(await new StartupUpdateChecker(updates).CheckOnceAsync(startupCancelled.Token) is null,"closing during startup checking produces no notice or error");
}
await UpdateService.SaveSourceAsync(origin+"/update.json");
var downloaded=await updates.DownloadAsync(available,null);Assert((await File.ReadAllBytesAsync(downloaded)).SequenceEqual(payload),"download SHA256 verified");
var incremental=await updates.CheckAsync(origin+"/incremental.json");
var target=Path.Combine(directory,"incremental-install");Directory.CreateDirectory(target);
await File.WriteAllTextAsync(Path.Combine(target,".inkstone-install"),"INKSTONE-1\nisolated");
await File.WriteAllTextAsync(Path.Combine(target,"Inkstone.Updater.exe"),"local helper fixture");
var statePath=Path.Combine(target,UpdateService.UpdateStateName);
await File.WriteAllTextAsync(statePath,JsonSerializer.Serialize(new{schema=1,version=UpdateService.CurrentVersion.ToString(3),runtimeFingerprint=sha,files=Array.Empty<object>()}));
var selected=UpdateService.SelectIncremental(incremental,target);
Assert(selected is not null,"matching incremental package selected from installation state");
var compatible=selected! with{FromVersion="*"};var compatibleManifest=incremental with{Incremental=[compatible]};
Assert(UpdateService.SelectIncremental(compatibleManifest,target)==compatible,"compatible incremental package supports non-adjacent installed versions");
var compatibleDownload=await updates.DownloadIncrementalAsync(compatibleManifest,compatible,null);
Assert((await File.ReadAllBytesAsync(compatibleDownload)).SequenceEqual(zipPayload),"compatible incremental package downloads with the same integrity checks");
Assert(UpdateService.SelectIncremental(available,target) is null,"old update manifest retains complete-installer fallback");
var archive=await updates.DownloadIncrementalAsync(incremental,selected!,null);
Assert((await File.ReadAllBytesAsync(archive)).SequenceEqual(zipPayload),"incremental package downloaded and SHA256 verified");
var tampered=selected! with{Sha256=new string('0',64)};
await Reject(async()=>{await updates.DownloadIncrementalAsync(incremental with{Incremental=[tampered]},tampered,null);},"tampered incremental package rejected");
await Reject(async()=>{await updates.CheckAsync(origin+"/incremental-invalid.json");},"insecure incremental URL rejected");
await File.WriteAllTextAsync(statePath,JsonSerializer.Serialize(new{schema=1,version=UpdateService.CurrentVersion.ToString(3),runtimeFingerprint=new string('f',64),files=Array.Empty<object>()}));
Assert(UpdateService.SelectIncremental(incremental,target) is null,"runtime change uses complete update instead of incompatible incremental package");
await File.WriteAllTextAsync(statePath,"{broken}");Assert(UpdateService.SelectIncremental(incremental,target) is null,"damaged installation catalogue falls back safely");
using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();await Reject(async()=>{await updates.DownloadIncrementalAsync(incremental,selected!,null,cancelled.Token);},"incremental download cancellation works");}
var completedDirectory=Path.Combine(Paths.UserData,"Updates",UpdateService.CurrentVersion.ToString(3));Directory.CreateDirectory(completedDirectory);
var completedInstaller=Path.Combine(completedDirectory,"InkstoneSetup.exe");await File.WriteAllBytesAsync(completedInstaller,payload);
var keptNote=Path.Combine(completedDirectory,"保留的文件.txt");await File.WriteAllTextAsync(keptNote,"用户文件");
Assert(UpdateService.CleanupInstalledPackages()==1&&!File.Exists(completedInstaller),"successful upgrade removes only already-installed update packages");
Assert(File.Exists(downloaded),"pending newer update package survives cleanup");
Assert(File.Exists(keptNote)&&File.Exists(savedSettings),"update cleanup preserves other files and settings");
using(var lockedInstaller=File.Open(completedInstaller,FileMode.Create,FileAccess.ReadWrite,FileShare.None)){
 Assert(UpdateService.CleanupInstalledPackages()==0&&File.Exists(completedInstaller),"busy update package cleanup is safely deferred");
}
UpdateService.CleanupInstalledPackages();
var bad=await updates.CheckAsync(origin+"/bad-hash.json");await Reject(async()=>{await updates.DownloadAsync(bad,null);},"tampered update rejected");
Assert(!Directory.EnumerateFiles(Paths.UserData,"*.download",SearchOption.AllDirectories).Any(),"partial update files removed");
await Reject(async()=>{await updates.CheckAsync(origin+"/malformed.json");},"malformed manifest rejected");
await Reject(async()=>{await updates.DownloadAsync(same,null);},"downgrade/reinstall download blocked");
await Reject(async()=>{await updates.CheckAsync("http://example.com/update.json");},"insecure remote update source rejected");
using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();await Reject(async()=>{await updates.CheckAsync(origin+"/update.json",cancelled.Token);},"update cancellation works");}
using(var resources=new ResourceResolver()){
 var local=Path.Combine(directory,"本地 图片.png");await File.WriteAllBytesAsync(local,Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1ioAAAAASUVORK5CYII="));
 Assert((await resources.ReadImageAsync(Uri.EscapeDataString("本地 图片.png"),directory)).StartsWith("data:image/png;base64,"),"encoded local image path resolves");
 Assert((await resources.ReadImageAsync(origin+"/image.png",directory)).StartsWith("data:image/png;base64,"),"network image embedded locally");
 await Reject(async()=>{await resources.ReadImageAsync("data:text/html;base64,PGgxPkJBRDwvaDE+",directory);},"non-image data URL rejected");
 await Reject(async()=>{await resources.ReadImageAsync("missing.png",directory);},"missing image reported");
}
stop.Cancel();listener.Stop();await server;
Assert(await new StartupUpdateChecker(updates).CheckOnceAsync() is null,"startup stays quiet when the update server is unavailable");
if (args.Contains("--https")) {
 using var network = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
 var index = await network.GetStringAsync("https://api.nuget.org/v3/index.json"); Assert(index.Contains("resources"),"production HTTPS transport available");
}
await File.WriteAllTextAsync(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{status="passed",checks=results},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"{results.Count} checks passed.");
