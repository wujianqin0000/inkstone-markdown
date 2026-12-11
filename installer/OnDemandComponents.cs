#if NET10_0_OR_GREATER
// Shared with the .NET Framework bootstrapper; deserialized fields are validated below.
#pragma warning disable CS8600, CS8602, CS8603, CS8604, CS8618, CS8625, SYSLIB0014
#endif
#pragma warning disable 0649
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace InkstoneSetup {
[DataContract] internal sealed class ComponentFile {
    [DataMember] public string id,version,url,sha256,entry,entrySha256;
    [DataMember] public long bytes,entryBytes;
}
[DataContract] internal sealed class ComponentCatalogue {
    [DataMember] public int schema;
    [DataMember] public string version,layout;
    [DataMember] public ComponentFile[] components;
}
internal static class OnDemandComponents {
    internal const string CatalogueName="components.json";
    internal static string Child(string root,string relative) {
        root=Path.GetFullPath(root).TrimEnd('\\');
        if(Path.IsPathRooted(relative))throw new IOException("组件路径无效。");
        var path=Path.GetFullPath(Path.Combine(root,relative));if(!path.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("组件路径超出目标目录。");
        for(var check=path;check.Length>=root.Length;check=Path.GetDirectoryName(check)){if((File.Exists(check)||Directory.Exists(check))&&(File.GetAttributes(check)&FileAttributes.ReparsePoint)!=0)throw new IOException("组件目录含链接。");if(check==root)break;}
        return path;
    }
    internal static string Hash(string file) { using(var input=File.OpenRead(file))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant(); }
    internal static bool Enabled(string app) { return File.Exists(Child(app,CatalogueName)); }
    internal static ComponentCatalogue Read(Stream stream) {
        if(stream==null)throw new IOException("缺少按需组件清单。");
        using(stream) {
            using(var data=new MemoryStream()) {
                var buffer=new byte[4096];int n;
                while((n=stream.Read(buffer,0,buffer.Length))>0){if(data.Length+n>65536)throw new IOException("组件清单过大。");data.Write(buffer,0,n);}
                data.Position=0;var value=(ComponentCatalogue)new DataContractJsonSerializer(typeof(ComponentCatalogue)).ReadObject(data);
                Version version;
                if(value==null||value.schema!=1||value.layout!="on-demand"||!Version.TryParse(value.version,out version)||version.Build<0||value.components==null||value.components.Length>8)throw new IOException("按需组件清单无效。");
                var ids=new HashSet<string>(StringComparer.Ordinal);
                foreach(var file in value.components) {
                    if(file==null||!Regex.IsMatch(file.id??"","^(core|decoder|desktop-runtime|webview2|pandoc)$")||!ids.Add(file.id)||!Regex.IsMatch(file.version??"","^[A-Za-z0-9.-]{1,40}$")||!Regex.IsMatch(file.sha256??"","^[a-f0-9]{64}$")||file.bytes<=0||file.bytes>1024L*1024*1024)throw new IOException("组件描述无效。");
                    ValidateUrl(file.url);
                    if(file.id=="pandoc"&&(file.entry!="pandoc.exe"||file.entryBytes<=0||!Regex.IsMatch(file.entrySha256??"","^[a-f0-9]{64}$")))throw new IOException("Word 组件描述无效。");
                }
                return value;
            }
        }
    }
    internal static ComponentCatalogue Read(string app) { return Read(File.OpenRead(Child(app,CatalogueName))); }
    internal static ComponentFile Find(ComponentCatalogue catalogue,string id) {
        var item=catalogue.components.SingleOrDefault(c=>c.id==id);if(item==null)throw new IOException("缺少组件描述："+id);return item;
    }
    internal static Uri ValidateUrl(string url) {
        Uri value;if(!Uri.TryCreate(url,UriKind.Absolute,out value)||value.UserInfo.Length>0||value.Fragment.Length>0||(value.Scheme!="https"&&!(value.Scheme=="http"&&value.IsLoopback)))throw new IOException("组件下载地址必须使用 HTTPS。");return value;
    }
    internal static bool Matches(string file,string hash,long bytes) {
        return File.Exists(file)&&new FileInfo(file).Length==bytes&&Hash(file)==hash;
    }
    private static string Label(string id) { switch(id){case "core":return "墨阅核心程序";case "decoder":return "组件解压工具";case "desktop-runtime":return "阅读运行环境";case "webview2":return "WebView2 阅读组件";case "pandoc":return "Word 转换组件";default:return "组件";} }
    internal static void Download(ComponentFile component,string destination,Action<int,string> report,CancellationToken cancellation) {
        // Read() validates metadata before callers can obtain a descriptor.
        ValidateUrl(component.url);
        if(component.bytes<=0||component.bytes>1024L*1024*1024||!Regex.IsMatch(component.sha256??"","^[a-f0-9]{64}$"))throw new IOException("组件下载校验信息无效。");
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        using(var gate=new Mutex(false,@"Local\InkstoneComponent-"+component.sha256.Substring(0,24))) {
            bool entered=false;var deadline=DateTime.UtcNow.AddMinutes(10);
            try {
                while(!entered){cancellation.ThrowIfCancellationRequested();try{entered=gate.WaitOne(200);}catch(AbandonedMutexException){entered=true;}if(!entered&&DateTime.UtcNow>deadline)throw new IOException("另一项组件准备尚未结束，请稍后重试。");}
                if(Matches(destination,component.sha256,component.bytes))return;
                DownloadResumable(component,destination,report,cancellation);
            } finally { if(entered)gate.ReleaseMutex(); }
        }
    }

    // Cache identity is the pinned content hash, not an expiring redirected URL or setup staging path.
    [DataContract] private sealed class DownloadState {
        [DataMember] public string url,sha256,validator;
        [DataMember] public long bytes;
        [DataMember] public int parts;
    }
    private sealed class RangeUnavailableException:IOException { internal RangeUnavailableException():base("服务器无法可靠地提供分块数据，改用单连接下载。"){} }
    private sealed class DownloadHttpException:IOException {
        internal readonly int Status;
        internal DownloadHttpException(int status,Exception cause):base("组件服务器返回 HTTP "+status+"。",cause){Status=status;}
    }
    private sealed class DownloadResponse:IDisposable {
        internal HttpWebResponse Response;
        internal CancellationTokenRegistration Registration;
        public void Dispose(){Response.Dispose();Registration.Dispose();}
    }
    private sealed class DownloadProgress {
        readonly object sync=new object();readonly long[] positions;readonly long size;readonly string label;readonly Action<int,string> report;
        readonly Stopwatch watch=Stopwatch.StartNew();long last=-1000,received;
        internal DownloadProgress(ComponentFile item,int count,Action<int,string> callback){positions=new long[count];size=item.bytes;label=Label(item.id);report=callback;}
        internal void Set(int index,long value,bool network) {
            lock(sync){if(network&&value>positions[index])received+=value-positions[index];positions[index]=value;
                if(report==null||watch.ElapsedMilliseconds-last<200)return;last=watch.ElapsedMilliseconds;
                var total=positions.Sum();var speed=received/Math.Max(.001,watch.Elapsed.TotalSeconds)/1048576d;
                report((int)Math.Min(99,total*100/size),"正在下载"+label+" · "+(total*100/size)+"%（"+(total/1048576d).ToString("F1")+" / "+(size/1048576d).ToString("F1")+" MiB） · "+speed.ToString("F1")+" MiB/s");
            }
        }
    }
    private static string DownloadCache(ComponentFile item) {
        var root=Environment.GetEnvironmentVariable("INKSTONE_DOWNLOAD_CACHE_DIR");
        if(string.IsNullOrWhiteSpace(root))root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Inkstone","DownloadCache");
        root=Path.GetFullPath(root);Directory.CreateDirectory(root);var cache=Child(root,item.sha256);Directory.CreateDirectory(cache);return cache;
    }
    private static void ClearDownloadCache(string cache) {
        // Delete only our fixed filenames. Never recursively remove an untrusted cache directory.
        foreach(var name in new[]{"state.json","state.tmp","part-0","part-1","part-2","part-3"}){var file=Child(cache,name);if(File.Exists(file))File.Delete(file);}
        if(Directory.Exists(cache)&&Directory.GetFileSystemEntries(cache).Length==0)Directory.Delete(cache);
    }
    private static DownloadState LoadDownloadState(string cache,ComponentFile item) {
        try {
            var file=Child(cache,"state.json");if(!File.Exists(file))return null;
            if(new FileInfo(file).Length>8192)return null;
            using(var stream=File.OpenRead(file)) {
                var state=(DownloadState)new DataContractJsonSerializer(typeof(DownloadState)).ReadObject(stream);
                if(state==null||state.url!=item.url||state.sha256!=item.sha256||state.bytes!=item.bytes||(state.parts!=1&&state.parts!=2&&state.parts!=4)||!ValidValidator(state.validator))return null;
                for(int i=0;i<state.parts;i++){var part=Child(cache,"part-"+i);if(File.Exists(part)&&new FileInfo(part).Length>PartLength(item.bytes,state.parts,i))return null;}
                return state;
            }
        }catch(System.Runtime.Serialization.SerializationException){return null;}catch(System.Xml.XmlException){return null;}
    }
    private static DownloadState PrepareDownloadState(string cache,ComponentFile item,int parts,string validator) {
        var state=LoadDownloadState(cache,item);
        if(state==null||state.parts!=parts||state.validator!=validator){ClearDownloadCache(cache);Directory.CreateDirectory(cache);state=new DownloadState{url=item.url,sha256=item.sha256,bytes=item.bytes,parts=parts,validator=validator};}
        var temporary=Child(cache,"state.tmp");using(var stream=new FileStream(temporary,FileMode.Create,FileAccess.Write,FileShare.None)){new DataContractJsonSerializer(typeof(DownloadState)).WriteObject(stream,state);stream.Flush(true);}
        var file=Child(cache,"state.json");if(File.Exists(file))File.Replace(temporary,file,null);else File.Move(temporary,file);return state;
    }
    private static long PartStart(long size,int count,int index){return size*index/count;}
    private static long PartLength(long size,int count,int index){return PartStart(size,count,index+1)-PartStart(size,count,index);}
    private static bool ValidValidator(string value) {
        if(string.IsNullOrEmpty(value)||value.Length>1024)return false;
        DateTimeOffset date;return Regex.IsMatch(value,"^\"[\\x21\\x23-\\x7e\\x80-\\xff]*\"$")||DateTimeOffset.TryParseExact(value,"R",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal,out date);
    }
    private static string Validator(HttpWebResponse response) {
        var etag=response.Headers["ETag"];
        if(!string.IsNullOrEmpty(etag)&&etag.StartsWith("\"",StringComparison.Ordinal)&&ValidValidator(etag))return etag;
        DateTimeOffset date;var modified=response.Headers["Last-Modified"];
        return DateTimeOffset.TryParse(modified,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal,out date)?date.UtcDateTime.ToString("R",System.Globalization.CultureInfo.InvariantCulture):"";
    }
    private static bool ContentRange(HttpWebResponse response,long start,long end,long size) {
        var match=Regex.Match(response.Headers["Content-Range"]??"","^bytes ([0-9]+)-([0-9]+)/([0-9]+)$");long a,b,c;
        return match.Success&&long.TryParse(match.Groups[1].Value,out a)&&long.TryParse(match.Groups[2].Value,out b)&&long.TryParse(match.Groups[3].Value,out c)&&a==start&&b==end&&c==size&&(response.ContentLength<0||response.ContentLength==end-start+1)&&string.IsNullOrEmpty(response.ContentEncoding);
    }
    private static bool Retryable(Exception error) {
        if(error is InvalidDataException||error is RangeUnavailableException)return false;
        var http=error as DownloadHttpException;if(http!=null)return http.Status==408||http.Status==429||http.Status>=500;
        var web=error as WebException;
        if(web!=null)return true;
        return error is IOException;
    }
    private static T RetryDownload<T>(Func<T> operation,Action<int,string> report,CancellationToken token) {
        for(int attempt=0;;attempt++){
            token.ThrowIfCancellationRequested();
            try{return operation();}catch(Exception error){token.ThrowIfCancellationRequested();if(!Retryable(error))throw;
                if(attempt>=2)throw new IOException("组件下载未完成，请检查网络后重试；已下载的可续传数据已保留。",error);
                if(report!=null)report(-1,"下载中断，正在重试（"+(attempt+1)+"/2）…");
                if(token.WaitHandle.WaitOne(500*(attempt+1)))token.ThrowIfCancellationRequested();
            }
        }
    }
    private static DownloadResponse OpenDownload(ComponentFile item,long start,long end,string validator,CancellationToken token) {
        var uri=ValidateUrl(item.url);
        ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
        for(int redirect=0;redirect<8;redirect++) {
            token.ThrowIfCancellationRequested();
            var request=(HttpWebRequest)WebRequest.Create(uri);
            request.AllowAutoRedirect=false;request.Timeout=20000;request.ReadWriteTimeout=20000;request.UserAgent="Inkstone-Components/1";
            request.ServicePoint.ConnectionLimit=Math.Max(request.ServicePoint.ConnectionLimit,4);
            request.Headers[HttpRequestHeader.AcceptEncoding]="identity";
            if(start>=0){request.AddRange(start,end);if(!string.IsNullOrEmpty(validator))request.Headers["If-Range"]=validator;}
            var registration=token.Register(request.Abort);HttpWebResponse response=null;
            try {
                response=(HttpWebResponse)request.GetResponse();
                var status=(int)response.StatusCode;
                if(status>=300&&status<400) {
                    var next=new Uri(uri,response.Headers["Location"]??"");ValidateUrl(next.AbsoluteUri);
                    if(uri.Scheme=="https"&&next.Scheme!="https")throw new IOException("组件下载重定向降低了连接安全性。");
                    uri=next;response.Dispose();registration.Dispose();continue;
                }
                if(status!=200&&status!=206)throw new IOException("组件服务器返回错误："+status);
                return new DownloadResponse{Response=response,Registration=registration};
            }catch(WebException error){var http=error.Response as HttpWebResponse;var code=http==null?0:(int)http.StatusCode;if(error.Response!=null)error.Response.Close();if(response!=null)response.Dispose();registration.Dispose();if(start>=0&&(code==400||code==405||code==416))throw new RangeUnavailableException();if(code!=0)throw new DownloadHttpException(code,error);throw;}
            catch{if(response!=null)response.Dispose();registration.Dispose();throw;}
        }
        throw new IOException("组件下载重定向过多。");
    }
    private static void ReadPart(HttpWebResponse response,string file,long offset,long length,int index,DownloadProgress progress,CancellationToken token) {
        using(var input=response.GetResponseStream())using(var output=new FileStream(file,offset==0?FileMode.Create:FileMode.Open,FileAccess.Write,FileShare.Read)) {
            output.Position=offset;var buffer=new byte[81920];long total=offset;int count;
            while((count=input.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();if(total+count>length)throw new InvalidDataException("组件下载超过预期分块大小。");output.Write(buffer,0,count);total+=count;progress.Set(index,total,true);}
            output.Flush(true);if(total!=length)throw new IOException("组件下载中断。");
        }
    }
    private static void DownloadSingle(ComponentFile item,string cache,Action<int,string> report,CancellationToken token) {
        var progress=new DownloadProgress(item,1,report);
        RetryDownload(delegate {
            var state=LoadDownloadState(cache,item);var file=Child(cache,"part-0");
            long offset=state!=null&&state.parts==1&&File.Exists(file)?new FileInfo(file).Length:0;
            if(offset==item.bytes){progress.Set(0,offset,false);return true;}
            using(var download=OpenDownload(item,offset>0?offset:-1,item.bytes-1,offset>0?state.validator:null,token)) {
                var response=download.Response;var validator=Validator(response);
                if((int)response.StatusCode==206){if(offset==0||validator!=state.validator||!ContentRange(response,offset,item.bytes-1,item.bytes))throw new RangeUnavailableException();}
                else {offset=0;if((response.ContentLength>=0&&response.ContentLength!=item.bytes)||!string.IsNullOrEmpty(response.ContentEncoding))throw new InvalidDataException("组件下载长度或编码与清单不符。");}
                PrepareDownloadState(cache,item,1,validator);progress.Set(0,offset,false);ReadPart(response,file,offset,item.bytes,0,progress,token);
            }
            return true;
        },report,token);
    }
    private static void DownloadParallel(ComponentFile item,string cache,int parts,string validator,Action<int,string> report,CancellationToken token) {
        PrepareDownloadState(cache,item,parts,validator);var progress=new DownloadProgress(item,parts,report);
        // Reserve actual simultaneous connections on .NET Framework, whose default is only two.
        using(var stop=CancellationTokenSource.CreateLinkedTokenSource(token)) {
            Exception failure=null;var sync=new object();var tasks=new Task[parts];
            for(int i=0;i<parts;i++){
                var index=i;var file=Child(cache,"part-"+index);var length=PartLength(item.bytes,parts,index);progress.Set(index,File.Exists(file)?new FileInfo(file).Length:0,false);
                tasks[i]=Task.Factory.StartNew(delegate {
                    try {RetryDownload(delegate {
                        long offset=File.Exists(file)?new FileInfo(file).Length:0;
                        if(string.IsNullOrEmpty(validator)&&offset<length)offset=0;
                        progress.Set(index,offset,false);if(offset==length)return true;
                        long start=PartStart(item.bytes,parts,index)+offset,end=PartStart(item.bytes,parts,index+1)-1;
                        using(var download=OpenDownload(item,start,end,validator,stop.Token)){
                            var response=download.Response;if((int)response.StatusCode!=206||!ContentRange(response,start,end,item.bytes)||Validator(response)!=validator)throw new RangeUnavailableException();
                            ReadPart(response,file,offset,length,index,progress,stop.Token);
                        }
                        return true;
                    },report,stop.Token);}catch(Exception error){lock(sync){if(failure==null)failure=error;}stop.Cancel();}
                },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            }
            Task.WaitAll(tasks);token.ThrowIfCancellationRequested();if(failure!=null)throw failure;
        }
    }
    private static void DownloadResumable(ComponentFile item,string destination,Action<int,string> report,CancellationToken token) {
        var cache=DownloadCache(item);var temporary=destination+"."+Guid.NewGuid().ToString("N")+".download";
        try {
            if(report!=null)report(0,"正在连接并准备下载"+Label(item.id)+"…");
            var state=LoadDownloadState(cache,item);if(state==null)ClearDownloadCache(cache);Directory.CreateDirectory(cache);
            bool parallelAttempt=false;
            try {
                bool complete=state!=null&&Enumerable.Range(0,state.parts).All(i=>File.Exists(Child(cache,"part-"+i))&&new FileInfo(Child(cache,"part-"+i)).Length==PartLength(item.bytes,state.parts,i));
                if(complete){/* Verify locally, including after cancellation immediately before activation. */}
                else if(state!=null&&state.parts==1)DownloadSingle(item,cache,report,token);
                else if(item.bytes>=4L*1024*1024){
                    parallelAttempt=true;
                    string validator=null;
                    using(var probe=RetryDownload(()=>OpenDownload(item,0,0,null,token),report,token)) {
                        if((int)probe.Response.StatusCode!=206||!ContentRange(probe.Response,0,0,item.bytes))throw new RangeUnavailableException();
                        validator=Validator(probe.Response);using(var body=probe.Response.GetResponseStream()){if(body.ReadByte()<0||body.ReadByte()!=-1)throw new RangeUnavailableException();}
                    }
                    DownloadParallel(item,cache,item.bytes>=16L*1024*1024?4:2,validator,report,token);
                }else DownloadSingle(item,cache,report,token);
            }catch(Exception error){token.ThrowIfCancellationRequested();if(!(error is RangeUnavailableException)&&!(parallelAttempt&&Retryable(error)))throw;ClearDownloadCache(cache);Directory.CreateDirectory(cache);if(report!=null)report(0,"分块或续传未完成，正在使用完整单连接下载…");DownloadSingle(item,cache,report,token);}
            token.ThrowIfCancellationRequested();
            if(report!=null)report(99,"正在校验"+Label(item.id)+"…");
            state=LoadDownloadState(cache,item);
            // No validator is needed for a fresh complete download, only for reusing partial data.
            int count=state!=null?state.parts:(item.bytes>=4L*1024*1024&&File.Exists(Child(cache,"part-1"))?(File.Exists(Child(cache,"part-3"))?4:2):1);
            using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))using(var sha=SHA256.Create()) {
                var buffer=new byte[81920];long total=0;
                for(int i=0;i<count;i++)using(var input=File.OpenRead(Child(cache,"part-"+i))){if(input.Length!=PartLength(item.bytes,count,i))throw new InvalidDataException("组件分块大小不符。");int read;while((read=input.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();output.Write(buffer,0,read);sha.TransformBlock(buffer,0,read,buffer,0);total+=read;}}
                sha.TransformFinalBlock(new byte[0],0,0);output.Flush(true);
                if(total!=item.bytes||BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant()!=item.sha256)throw new InvalidDataException("组件 SHA-256 校验失败，未启用下载文件。");
            }
            token.ThrowIfCancellationRequested();if(File.Exists(destination))File.Replace(temporary,destination,null);else File.Move(temporary,destination);
            ClearDownloadCache(cache);if(report!=null)report(100,Label(item.id)+"下载完成，校验通过。");
        }catch(InvalidDataException){ClearDownloadCache(cache);throw;}
        finally {
            if(File.Exists(temporary))File.Delete(temporary);
            if(Directory.Exists(cache)&&LoadDownloadState(cache,item)==null)ClearDownloadCache(cache);
        }
    }
    internal static void ExtractZip(string archive,string destination) {
        Directory.CreateDirectory(destination);long total=0;var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using(var zip=ZipFile.OpenRead(archive)) {
            if(zip.Entries.Count>10000)throw new IOException("核心包文件过多。");
            foreach(var item in zip.Entries) {
                var name=item.FullName;if(name.Contains('\\')||name.Contains(':')||name.StartsWith("/")||!names.Add(name)||(item.ExternalAttributes>>16&0xf000)==0xa000)throw new IOException("核心包包含不安全路径。");
                if(name.EndsWith("/")){Child(destination,name.TrimEnd('/'));continue;}
                var path=Child(destination,name.Replace('/','\\'));total+=item.Length;if(total>1024L*1024*1024)throw new IOException("核心包过大。");
                Directory.CreateDirectory(Path.GetDirectoryName(path));using(var input=item.Open())using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))input.CopyTo(output);
                if(new FileInfo(path).Length!=item.Length)throw new IOException("核心包解压不完整。");
            }
        }
    }
    internal static bool HasWebView() {
        const string guid="{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})foreach(var prefix in new[]{@"Software\Microsoft\EdgeUpdate\Clients\",@"Software\WOW6432Node\Microsoft\EdgeUpdate\Clients\"})using(var key=hive.OpenSubKey(prefix+guid)){Version v;if(key!=null&&Version.TryParse(key.GetValue("pv") as string,out v)&&v>new Version(0,0,0,0))return true;}
        return false;
    }
    internal static void EnsureWebView(string app,Action<int,string> report,CancellationToken token) {
        if(HasWebView())return;
        var item=Find(Read(app),"webview2");var file=Child(app,@".components\webview2-"+item.sha256.Substring(0,16)+".exe");Download(item,file,report,token);
        RegisterOwned(app,new[]{file});
        try {
            if(report!=null)report(-1,"正在安装微软 WebView2 阅读组件…");
            using(var process=Process.Start(new ProcessStartInfo(file,"/silent /install"){UseShellExecute=false,CreateNoWindow=true}))Wait(process,token);
            if(!HasWebView())throw new IOException("WebView2 安装未完成，可稍后重新启动墨阅重试。");
        } finally { try{File.Delete(file);}catch(IOException){} }
    }
    internal static void Wait(Process process,CancellationToken token) {
        var deadline=DateTime.UtcNow.AddMinutes(5);
        while(!process.WaitForExit(200)) {
            if(token.IsCancellationRequested||DateTime.UtcNow>deadline){try{process.Kill();process.WaitForExit();}catch{}token.ThrowIfCancellationRequested();throw new IOException("组件准备超时。");}
        }
        if(process.ExitCode!=0)throw new IOException("组件准备未完成（"+process.ExitCode+"）。");
    }
    internal static void PrepareRuntime(string app,Action<int,string> report,CancellationToken token) {
        var catalogue=Read(app);
        Download(Find(catalogue,"decoder"),Child(app,@".runtime-support\7zr.exe"),report,token);
        Download(Find(catalogue,"desktop-runtime"),Child(app,@".runtime-support\desktop.7z"),report,token);
        RegisterOwned(app,new[]{Child(app,@".runtime-support\7zr.exe"),Child(app,@".runtime-support\desktop.7z")});
    }
    private static string PandocFolder(string app,ComponentFile item) { return Child(app,@".components\pandoc-"+item.version+"-"+item.entrySha256.Substring(0,16)); }
    internal static string PandocPath(string app) {
        if(!Enabled(app))return Path.Combine(app,"Tools","pandoc","pandoc.exe");
        var item=Find(Read(app),"pandoc");return Child(PandocFolder(app,item),"pandoc.exe");
    }
    internal static string EnsurePandoc(string app,Action<int,string> report,CancellationToken token) {
        if(!Enabled(app))return PandocPath(app);
        var catalogue=Read(app);var item=Find(catalogue,"pandoc");var folder=PandocFolder(app,item);var target=Child(folder,"pandoc.exe");
        using(var gate=new Mutex(false,@"Local\InkstonePandoc-"+item.entrySha256.Substring(0,24))) {
            bool entered=false;var deadline=DateTime.UtcNow.AddMinutes(10);try {
                while(!entered){token.ThrowIfCancellationRequested();try{entered=gate.WaitOne(200);}catch(AbandonedMutexException){entered=true;}if(!entered&&DateTime.UtcNow>deadline)throw new IOException("Word 组件正在准备，请稍后重试。");}
                if(Matches(target,item.entrySha256,item.entryBytes)){RegisterOwned(app,Directory.GetFiles(folder,"*",SearchOption.AllDirectories));return target;}
                var decoder=Child(app,@".runtime-support\7zr.exe");Download(Find(catalogue,"decoder"),decoder,report,token);
                var archive=Child(app,@".components\pandoc-"+item.sha256.Substring(0,16)+".7z");Download(item,archive,report,token);
                RegisterOwned(app,new[]{decoder,archive});
                var staging=Child(app,@".components\pandoc-prepare-"+Guid.NewGuid().ToString("N"));
                try {
                    if(report!=null)report(-1,"正在准备 Word 转换组件…");
                    using(var process=Process.Start(new ProcessStartInfo(decoder,"x \""+archive+"\" -o\""+staging+"\" -y -bso0 -bsp0"){UseShellExecute=false,CreateNoWindow=true}))Wait(process,token);
                    if(!Matches(Child(staging,"pandoc.exe"),item.entrySha256,item.entryBytes))throw new InvalidDataException("Word 转换组件解压校验失败。");
                    Directory.CreateDirectory(folder);
                    foreach(var source in Directory.GetFiles(staging,"*",SearchOption.AllDirectories)) {
                        var relative=source.Substring(staging.Length+1);Child(staging,relative);var destination=Child(folder,relative);Directory.CreateDirectory(Path.GetDirectoryName(destination));File.Copy(source,destination,true);
                    }
                    RegisterOwned(app,Directory.GetFiles(folder,"*",SearchOption.AllDirectories).Concat(new[]{decoder}));
                    File.Delete(archive);return target;
                } finally { if(Directory.Exists(staging)){Child(app,@".components\"+Path.GetFileName(staging));Directory.Delete(staging,true);} }
            } finally { if(entered)gate.ReleaseMutex(); }
        }
    }
    internal static void RegisterOwned(string app,IEnumerable<string> added) {
        var identity=BitConverter.ToString(SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(app).ToUpperInvariant()))).Replace("-","").Substring(0,24);
        using(var gate=new Mutex(false,@"Local\InkstoneOwnership-"+identity)) {
            bool entered=false;try{try{entered=gate.WaitOne(60000);}catch(AbandonedMutexException){entered=true;}if(!entered)throw new IOException("组件安装记录正在写入，请稍后重试。");RegisterOwnedCore(app,added);}finally{if(entered)gate.ReleaseMutex();}
        }
    }
    private static void RegisterOwnedCore(string app,IEnumerable<string> added) {
        var manifest=Child(app,".inkstone-files.txt");var hashFile=Child(app,".inkstone-hashes.txt");
        if(!File.Exists(Child(app,".inkstone-install"))||!File.Exists(manifest)||!File.Exists(hashFile))return;
        var files=new HashSet<string>(File.ReadAllLines(manifest),StringComparer.OrdinalIgnoreCase);var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var line in File.ReadAllLines(hashFile)){var parts=line.Split('|');if(parts.Length==2)hashes[parts[0]]=parts[1];}
        bool changed=false;
        foreach(var path in added){var full=Path.GetFullPath(path);if(!full.StartsWith(Path.GetFullPath(app).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("组件文件超出程序目录。");var relative=full.Substring(Path.GetFullPath(app).TrimEnd('\\').Length+1);Child(app,relative);var addedFile=files.Add(relative);if(addedFile)changed=true;
            if(!addedFile&&hashes.ContainsKey(relative)&&((relative.StartsWith(@".runtime\",StringComparison.OrdinalIgnoreCase)&&relative!=@".runtime\.inkstone-ready")||relative.StartsWith(@".components\pandoc-",StringComparison.OrdinalIgnoreCase)))continue;
            var hash=Hash(full).ToUpperInvariant();string prior;if(!hashes.TryGetValue(relative,out prior)||prior!=hash){hashes[relative]=hash;changed=true;}
        }
        if(!changed)return;
        AtomicText(hashFile,string.Join(Environment.NewLine,hashes.Select(p=>p.Key+"|"+p.Value))+Environment.NewLine);
        AtomicText(manifest,string.Join(Environment.NewLine,files.OrderBy(s=>s))+Environment.NewLine);
    }
    internal static string[] PreservePandoc(string app) {
        var catalogue=Read(app);var item=Find(catalogue,"pandoc");var folder=PandocFolder(app,item);var target=Child(folder,"pandoc.exe");
        if(!Matches(target,item.entrySha256,item.entryBytes))return new string[0];
        var result=Directory.GetFiles(folder,"*",SearchOption.AllDirectories).ToList();var decoder=Child(app,@".runtime-support\7zr.exe");var descriptor=Find(catalogue,"decoder");if(Matches(decoder,descriptor.sha256,descriptor.bytes))result.Add(decoder);return result.ToArray();
    }
    private static void AtomicText(string path,string text) {
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){var bytes=new UTF8Encoding(false).GetBytes(text);output.Write(bytes,0,bytes.Length);output.Flush(true);}File.Replace(temp,path,null);}finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
}
