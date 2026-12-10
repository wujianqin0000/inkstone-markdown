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
var downloaded=await updates.DownloadAsync(available,null);Assert((await File.ReadAllBytesAsync(downloaded)).SequenceEqual(payload),"download SHA256 verified");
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
if (args.Contains("--https")) {
 using var network = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
 var index = await network.GetStringAsync("https://api.nuget.org/v3/index.json"); Assert(index.Contains("resources"),"production HTTPS transport available");
}
await File.WriteAllTextAsync(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{status="passed",checks=results},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"{results.Count} checks passed.");
