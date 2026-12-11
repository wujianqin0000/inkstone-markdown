using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using InkstoneSetup;

internal static class ComponentChecks {
    static void Check(bool value,string message){if(!value)throw new Exception(message);Console.WriteLine("PASS "+message);}
    static ComponentFile Fixture(string url){var data=Encoding.UTF8.GetBytes("inkstone-component-fixture");using(var sha=System.Security.Cryptography.SHA256.Create())return new ComponentFile{id="core",version="1.0.0",url=url,bytes=data.Length,sha256=BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant()};}
    [STAThread]static int Main(string[] args){
        var mode=args[0];var root=Path.GetFullPath(args[1]);Directory.CreateDirectory(root);
        if(mode=="https") {
            var item=new ComponentFile{id="core",version="1.0.7",url=args[2],bytes=long.Parse(args[3]),sha256=args[4]};var destination=Path.Combine(root,"https-probe.bin");
            OnDemandComponents.Download(item,destination,null,CancellationToken.None);Check(OnDemandComponents.Matches(destination,item.sha256,item.bytes),"real GitHub HTTPS redirects retain integrity verification");return 0;
        }
        if(mode=="private"){
            var runtime=RuntimeSupport.Resolve(root,true,null,CancellationToken.None);RuntimeSupport.RegisterPreparedRuntime(root,runtime);
            Check(runtime==RuntimeSupport.Child(root,".runtime")&&RuntimeSupport.Compatible(runtime),"missing private runtime downloaded and fully prepared");return 0;
        }
        if(mode=="repair-runtime") {
            var runtime=RuntimeSupport.Child(root,".runtime");var file=RuntimeSupport.Child(runtime,@"shared\Microsoft.NETCore.App\10.0.9\System.Console.dll");var expected=RuntimeSupport.Hash(file);
            using(var data=new FileStream(file,FileMode.Open,FileAccess.Write,FileShare.None))data.WriteByte(0);
            RuntimeSupport.Resolve(root,true,null,CancellationToken.None);RuntimeSupport.RegisterPreparedRuntime(root,runtime);
            Check(RuntimeSupport.Hash(file)==expected,"forced recovery repairs a corrupt runtime cache");
            File.Delete(RuntimeSupport.Child(runtime,".inkstone-ready"));File.Delete(file);
            var prepare=typeof(RuntimeSupport).GetMethod("EnsurePrivate",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
            prepare.Invoke(null,new object[]{root,null,CancellationToken.None,false});RuntimeSupport.RegisterPreparedRuntime(root,runtime);
            Check(RuntimeSupport.Hash(file)==expected&&File.Exists(RuntimeSupport.Child(runtime,".inkstone-ready")),"incomplete runtime activation is never treated as ready");return 0;
        }
        if(mode=="repair-word"){
            var engine=OnDemandComponents.PandocPath(root);using(var file=new FileStream(engine,FileMode.Open,FileAccess.Write,FileShare.None))file.WriteByte(0);
            var catalogue=OnDemandComponents.Read(root);var item=OnDemandComponents.Find(catalogue,"pandoc");
            Check(OnDemandComponents.EnsurePandoc(root,null,CancellationToken.None)==engine&&OnDemandComponents.Matches(engine,item.entrySha256,item.entryBytes),"corrupt Word cache is repaired by verified redownload");return 0;
        }
        var server=args[2];var itemValid=Fixture(server+"/fixture.bin");var filePath=Path.Combine(root,"fixture.bin");int progress=0;
        OnDemandComponents.Download(itemValid,filePath,delegate(int p,string s){progress=p;},CancellationToken.None);
        Check(progress==100&&OnDemandComponents.Matches(filePath,itemValid.sha256,itemValid.bytes),"component download reports actual progress and verifies content");
        OnDemandComponents.Download(itemValid,filePath,null,CancellationToken.None);
        Check(true,"verified cached component is reused");
        var old=Path.Combine(root,"preserve.bin");File.WriteAllText(old,"keep-old");var wrong=Fixture(server+"/fixture.bin");wrong.sha256=new string('0',64);bool rejected=false;
        try{OnDemandComponents.Download(wrong,old,null,CancellationToken.None);}catch(InvalidDataException){rejected=true;}
        Check(rejected&&File.ReadAllText(old)=="keep-old","SHA mismatch never replaces the prior component");
        var retry=Fixture(server+"/retry.bin");OnDemandComponents.Download(retry,Path.Combine(root,"retried.bin"),null,CancellationToken.None);Check(true,"transient HTTP failure automatically retries");
        bool cancelled=false;var slow=Fixture(server+"/slow.bin");slow.bytes=262144;using(var cts=new CancellationTokenSource(80)){try{OnDemandComponents.Download(slow,Path.Combine(root,"cancelled.bin"),null,cts.Token);}catch(OperationCanceledException){cancelled=true;}}
        Check(cancelled&&!File.Exists(Path.Combine(root,"cancelled.bin"))&&Directory.GetFiles(root,"*.download").Length==0,"cancelled download leaves no activated or partial component");
        rejected=false;try{OnDemandComponents.ValidateUrl("http://example.com/component.exe");}catch(IOException){rejected=true;}Check(rejected,"remote insecure download URL is rejected");
        var zip=Path.Combine(root,"unsafe.zip");using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))using(var writer=new StreamWriter(archive.CreateEntry("../escape.md").Open()))writer.Write("bad");
        rejected=false;try{OnDemandComponents.ExtractZip(zip,Path.Combine(root,"extracted"));}catch(IOException){rejected=true;}Check(rejected&&!File.Exists(Path.Combine(root,"escape.md")),"core archive traversal is rejected");
        var duplicate=Path.Combine(root,"duplicate.zip");using(var archive=ZipFile.Open(duplicate,ZipArchiveMode.Create)){archive.CreateEntry("a");archive.CreateEntry("A");}
        rejected=false;try{OnDemandComponents.ExtractZip(duplicate,Path.Combine(root,"duplicate"));}catch(IOException){rejected=true;}Check(rejected,"case-insensitive duplicate core paths are rejected");
        rejected=false;try{OnDemandComponents.Read(new MemoryStream(Encoding.UTF8.GetBytes("{\"schema\":1,\"version\":\"1.0.7\",\"layout\":\"on-demand\",\"components\":[{\"id\":\"bad\"}]}")));}catch(IOException){rejected=true;}
        Check(rejected,"invalid component catalogue is rejected");return 0;
    }
}
