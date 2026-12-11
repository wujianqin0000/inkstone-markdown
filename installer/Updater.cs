using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using InkstoneSetup;

internal sealed class UpdateFile { public string path; public string sha256; public long size; }
internal sealed class UpdateState { public int schema; public string version; public string runtimeFingerprint; public UpdateFile[] files; }
internal sealed class DeltaManifest { public int schema; public string fromVersion,version,runtimeFingerprint; public UpdateFile[] files,targetFiles; public string[] deleted; }
internal sealed class UpdatePlan { public string target,archive,sha256,fromVersion,version; public int parentId; public long parentStarted; public string[] restartArguments; public bool restart,silent; }
internal sealed class BackupFile { public string path,sha256; public bool existed; }
internal sealed class UpdateJournal { public string phase,transaction; public BackupFile[] files; public string registryVersion; }

internal static class Updater {
    const string StateFile=".inkstone-update-state.json",Control=".inkstone-update",Pending=".inkstone-update/pending.json";
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer { MaxJsonLength=8*1024*1024 };
    static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;
    static string log;
    static void Log(string message){if(log!=null)File.AppendAllText(log,DateTime.UtcNow.ToString("O")+" "+message+Environment.NewLine);}
    static T Read<T>(string file){if(new FileInfo(file).Length>8*1024*1024)throw new IOException("更新清单过大。");return Json.Deserialize<T>(File.ReadAllText(file));}
    static void AtomicText(string file,string text){
        var temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){var bytes=new UTF8Encoding(false).GetBytes(text);stream.Write(bytes,0,bytes.Length);stream.Flush(true);}if(File.Exists(file))File.Replace(temporary,file,null);else File.Move(temporary,file);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    static void CopyAtomic(string source,string destination){
        Directory.CreateDirectory(Path.GetDirectoryName(destination));var temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var input=File.OpenRead(source))using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){input.CopyTo(output);output.Flush(true);}if(File.Exists(destination))File.Replace(temporary,destination,null);else File.Move(temporary,destination);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    static void CopyEntry(ZipArchiveEntry entry,Stream output,long expected){
        long count=0;var buffer=new byte[81920];using(var input=entry.Open()){int n;while((n=input.Read(buffer,0,buffer.Length))>0){count+=n;if(count>expected)throw new IOException("更新文件解压长度无效。");output.Write(buffer,0,n);}}
        if(count!=expected)throw new IOException("更新文件解压不完整。");
    }
    static string Child(string root,string relative){return RuntimeSupport.Child(root,relative.Replace('/','\\'));}
    static string PathName(string relative){
        if(string.IsNullOrEmpty(relative)||relative.Contains('\\')||relative.Contains(':')||relative.StartsWith("/")||relative.EndsWith("/"))throw new IOException("更新路径无效。");
        foreach(var part in relative.Split('/'))if(part=="."||part==".."||part.Length==0||part.EndsWith(".")||part.EndsWith(" ")||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new IOException("更新路径无效。");
        if(relative.StartsWith(Control+"/",StringComparison.OrdinalIgnoreCase)||relative.StartsWith(".runtime",StringComparison.OrdinalIgnoreCase)||relative==".inkstone-install"||relative==".inkstone-files.txt"||relative==".inkstone-hashes.txt")throw new IOException("增量包不能修改安装控制或运行库目录。");
        return relative;
    }
    static bool VersionIs(string actual,string expected){Version a,b;return Version.TryParse(actual,out a)&&Version.TryParse(expected,out b)&&a.Major==b.Major&&a.Minor==b.Minor&&a.Build==b.Build;}
    static Dictionary<string,UpdateFile> Index(UpdateFile[] files){
        if(files==null||files.Length>10000)throw new IOException("更新文件清单无效。");
        var result=new Dictionary<string,UpdateFile>(Names);
        foreach(var file in files){PathName(file.path);if(file.size<0||file.size>1024L*1024*1024||file.sha256==null||file.sha256.Length!=64||file.sha256.Any(c=>!Uri.IsHexDigit(c))||result.ContainsKey(file.path))throw new IOException("更新文件校验信息无效。");result.Add(file.path,file);}
        return result;
    }
    static void ValidateTarget(string target){
        if(target.Length<5||!File.Exists(Child(target,".inkstone-install"))||!File.ReadAllText(Child(target,".inkstone-install")).StartsWith("INKSTONE-1\n",StringComparison.Ordinal))throw new IOException("目标不是墨阅安装目录。");
    }
    static void WaitForExit(UpdatePlan plan){
        if(plan.parentId>0)try{using(var parent=Process.GetProcessById(plan.parentId)){if(parent.StartTime.ToUniversalTime().Ticks==plan.parentStarted&&!parent.WaitForExit(90000))throw new IOException("请保存并关闭墨阅后重试更新。");}}catch(ArgumentException){}
        var deadline=DateTime.UtcNow.AddSeconds(30);
        while(true){bool running=false;foreach(var process in Process.GetProcessesByName("Inkstone").Concat(Process.GetProcessesByName("Inkstone.App")))using(process){try{if(Names.Equals(Path.GetDirectoryName(process.MainModule.FileName),plan.target))running=true;}catch(System.ComponentModel.Win32Exception){}catch(InvalidOperationException){}}
            if(!running)return;if(DateTime.UtcNow>deadline)throw new IOException("请保存并关闭其他墨阅窗口后重试更新。");Thread.Sleep(150);}
    }
    static string RegistryVersion(string target){using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Inkstone"))return key!=null&&Names.Equals(key.GetValue("InstallLocation") as string,target)?key.GetValue("DisplayVersion") as string:null;}
    static void WriteRegistry(string target,string version){if(RegistryVersion(target)==null||version==null)return;using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Inkstone",true))key.SetValue("DisplayVersion",version);}
    static void RemoveTree(string root,string relative){var folder=Child(root,relative);if(!Directory.Exists(folder))return;foreach(var entry in Directory.GetFileSystemEntries(folder)){var rel=entry.Substring(root.Length+1).Replace('\\','/');Child(root,rel);if(Directory.Exists(entry))RemoveTree(root,rel);else File.Delete(entry);}Directory.Delete(folder);}
    static void Finish(string root,UpdateJournal journal){File.Delete(Child(root,Pending));try{RemoveTree(root,Control+"/"+journal.transaction);}catch(IOException){}catch(UnauthorizedAccessException){}}
    static void Recover(string root){
        ValidateTarget(root);var pending=Child(root,Pending);if(!File.Exists(pending))return;
        var journal=Read<UpdateJournal>(pending);Guid id;if(!Guid.TryParseExact(journal.transaction,"N",out id))throw new IOException("更新恢复记录无效。");
        if(journal.phase=="applying"){
            if(journal.files==null)throw new IOException("更新备份记录无效。");
            foreach(var item in journal.files.Reverse()){
                // Journal metadata includes installer ownership files in addition to package paths.
                string destination=Child(root,item.path),backup=Child(root,Control+"/"+journal.transaction+"/backup/"+item.path);
                if(item.existed){if(!File.Exists(backup)||RuntimeSupport.Hash(backup)!=item.sha256)throw new IOException("更新备份缺失或校验失败，已保留恢复记录。");CopyAtomic(backup,destination);}else if(File.Exists(destination))File.Delete(destination);
            }
            WriteRegistry(root,journal.registryVersion);Log("ROLLBACK_COMPLETE");
        }else if(journal.phase!="preparing"&&journal.phase!="committed")throw new IOException("更新恢复状态无效。");
        Finish(root,journal);
    }
    static void Apply(UpdatePlan plan){
        var root=plan.target;ValidateTarget(root);Recover(root);
        if(!VersionIs(FileVersionInfo.GetVersionInfo(Child(root,"Inkstone.exe")).FileVersion,plan.fromVersion)||Version.Parse(plan.version)<=Version.Parse(plan.fromVersion))throw new IOException("更新基线版本不匹配。");
        if(RuntimeSupport.Hash(plan.archive)!=plan.sha256.ToLowerInvariant())throw new IOException("增量包 SHA-256 校验失败。");
        var old=Read<UpdateState>(Child(root,StateFile));if(old.schema!=1||old.version!=plan.fromVersion)throw new IOException("安装目录不支持此增量包，请使用完整更新。");
        var previous=Index(old.files);string transaction=Guid.NewGuid().ToString("N"),folder=Control+"/"+transaction;
        Directory.CreateDirectory(Child(root,folder));
        var journal=new UpdateJournal{phase="preparing",transaction=transaction,registryVersion=RegistryVersion(root)};
        AtomicText(Child(root,Pending),Json.Serialize(journal));
        try{
            DeltaManifest delta;Dictionary<string,UpdateFile> changed,next;
            using(var archive=ZipFile.OpenRead(plan.archive)){
                var descriptor=archive.GetEntry("delta.json");if(descriptor==null||descriptor.Length>8*1024*1024)throw new IOException("增量包清单无效。");
                using(var content=new MemoryStream()){CopyEntry(descriptor,content,descriptor.Length);delta=Json.Deserialize<DeltaManifest>(Encoding.UTF8.GetString(content.ToArray()));}
                if(delta.schema!=1||(delta.fromVersion!="*"&&delta.fromVersion!=old.version)||delta.version!=plan.version||delta.runtimeFingerprint!=old.runtimeFingerprint)throw new IOException("增量包版本或运行库不匹配。");
                changed=Index(delta.files);next=Index(delta.targetFiles);
                foreach(var required in new[]{"Inkstone.exe","Inkstone.App.exe","Inkstone.dll","Inkstone.runtimeconfig.json","Inkstone.Updater.exe"})if(!next.ContainsKey(required))throw new IOException("新程序文件不完整。");
                var expected=new HashSet<string>(next.Values.Where(f=>!previous.ContainsKey(f.path)||previous[f.path].sha256!=f.sha256).Select(f=>f.path),Names);expected.Add(StateFile);
                if(delta.fromVersion=="*" ? !expected.IsSubsetOf(changed.Keys) : !expected.SetEquals(changed.Keys))throw new IOException("增量文件集合不完整。");
                foreach(var file in changed.Values)if(file.path!=StateFile&&(!next.ContainsKey(file.path)||next[file.path].sha256!=file.sha256||next[file.path].size!=file.size))throw new IOException("增量文件与目标清单不一致。");
                if(delta.fromVersion=="*")delta.deleted=previous.Keys.Where(p=>!next.ContainsKey(p)).ToArray();
                var deleted=new HashSet<string>((delta.deleted??new string[0]).Select(PathName),Names);
                if(!deleted.SetEquals(previous.Keys.Where(p=>!next.ContainsKey(p))))throw new IOException("增量删除清单不匹配。");
                var entries=new HashSet<string>(Names);long total=0;
                foreach(var entry in archive.Entries){
                    if(entry.FullName.EndsWith("/")){var directory=PathName(entry.FullName.TrimEnd('/'));if(entry.Length!=0||(entry.ExternalAttributes>>16&0xf000)==0xa000||!changed.Keys.Any(p=>p.StartsWith(directory+"/",StringComparison.OrdinalIgnoreCase)))throw new IOException("增量包目录无效。");continue;}
                    if(!entries.Add(entry.FullName))throw new IOException("增量包含重复路径。");
                    if(entry.FullName=="delta.json")continue;PathName(entry.FullName);
                    UpdateFile expectedFile;if(!changed.TryGetValue(entry.FullName,out expectedFile)||entry.Length!=expectedFile.size||(entry.ExternalAttributes>>16&0xf000)==0xa000)throw new IOException("增量包文件无效。");
                    total+=entry.Length;if(total>1024L*1024*1024)throw new IOException("增量文件超过 1 GB。");
                    var file=Child(root,folder+"/content/"+entry.FullName);Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using(var output=File.Create(file))CopyEntry(entry,output,expectedFile.size);
                    if(RuntimeSupport.Hash(file)!=expectedFile.sha256)throw new IOException("增量文件校验失败："+entry.FullName);
                }
                var archiveExpected=new HashSet<string>(changed.Keys,Names);archiveExpected.Add("delta.json");if(!archiveExpected.SetEquals(entries))throw new IOException("增量包缺少文件。");
                var newState=Read<UpdateState>(Child(root,folder+"/content/"+StateFile));var stateFiles=Index(newState.files);
                if(newState.schema!=1||newState.version!=delta.version||newState.runtimeFingerprint!=delta.runtimeFingerprint||stateFiles.Count!=next.Count||next.Any(p=>!stateFiles.ContainsKey(p.Key)||stateFiles[p.Key].sha256!=p.Value.sha256||stateFiles[p.Key].size!=p.Value.size))throw new IOException("目标版本文件目录不一致。");
            }
            var preserved=new HashSet<string>(Names);
            foreach(var file in previous.Values){var installed=Child(root,file.path);if(!File.Exists(installed)||RuntimeSupport.Hash(installed)!=file.sha256){if(file.path.StartsWith("Samples/",StringComparison.OrdinalIgnoreCase))preserved.Add(file.path);else throw new IOException("原程序文件已改变，请使用完整更新："+file.path);}}
            foreach(var file in changed.Values){var destination=Child(root,file.path);if(file.path!=StateFile&&!previous.ContainsKey(file.path)&&File.Exists(destination))throw new IOException("新程序文件与个人文件重名，已停止更新："+file.path);}
            var operations=changed.Keys.Concat(delta.deleted??new string[0]).Where(p=>!preserved.Contains(p)).Concat(new[]{".inkstone-files.txt",".inkstone-hashes.txt"}).Distinct(Names).ToArray();
            journal.files=operations.Select(p=>new BackupFile{path=p,existed=File.Exists(Child(root,p))}).ToArray();
            foreach(var item in journal.files)if(item.existed){var source=Child(root,item.path);using(var test=File.Open(source,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}var backup=Child(root,folder+"/backup/"+item.path);CopyAtomic(source,backup);item.sha256=RuntimeSupport.Hash(backup);}
            journal.phase="applying";AtomicText(Child(root,Pending),Json.Serialize(journal));Log("APPLYING");
            foreach(var file in changed.Values)if(!preserved.Contains(file.path))CopyAtomic(Child(root,folder+"/content/"+file.path),Child(root,file.path));
            foreach(var file in delta.deleted??new string[0])if(!preserved.Contains(file)&&File.Exists(Child(root,file)))File.Delete(Child(root,file));
            var owned=new HashSet<string>(File.ReadAllLines(Child(root,".inkstone-files.txt")),Names);
            var hashes=new Dictionary<string,string>(Names);foreach(var line in File.ReadAllLines(Child(root,".inkstone-hashes.txt"))){var parts=line.Split('|');if(parts.Length==2)hashes[parts[0]]=parts[1];}
            foreach(var file in delta.deleted??new string[0]){owned.Remove(file.Replace('/','\\'));hashes.Remove(file.Replace('/','\\'));}
            foreach(var file in next.Values.Concat(new[]{changed[StateFile]})){var relative=file.path.Replace('/','\\');owned.Add(relative);hashes[relative]=file.sha256.ToUpperInvariant();}
            AtomicText(Child(root,".inkstone-files.txt"),string.Join(Environment.NewLine,owned.OrderBy(p=>p)) + Environment.NewLine);
            AtomicText(Child(root,".inkstone-hashes.txt"),string.Join(Environment.NewLine,hashes.Select(p=>p.Key+"|"+p.Value))+Environment.NewLine);
            if(!VersionIs(FileVersionInfo.GetVersionInfo(Child(root,"Inkstone.exe")).FileVersion,plan.version))throw new IOException("新程序版本不正确。");
            var mode=File.ReadAllLines(Child(root,RuntimeSupport.ModeFile));if(mode.Length<2||!RuntimeSupport.Compatible(mode[1]))throw new IOException("运行库已改变，请使用完整更新。");
            Log("HEALTH_PROBE");using(var process=Process.Start(RuntimeSupport.Start(Child(root,"Inkstone.App.exe"),"--update-probe",mode[1]))){if(!process.WaitForExit(45000)){try{process.Kill();process.WaitForExit();}catch{}throw new IOException("新版启动检查超时。");}if(process.ExitCode!=0)throw new IOException("新版启动检查失败，正在恢复原版。");}
            WriteRegistry(root,plan.version);journal.phase="committed";AtomicText(Child(root,Pending),Json.Serialize(journal));Log("UPDATE_COMMITTED");Finish(root,journal);
        }catch{Recover(root);throw;}
    }
    internal static string Quote(string value){var result="\"";int slashes=0;foreach(var c in value){if(c=='\\'){slashes++;continue;}result+=new string('\\',slashes*(c=='\"'?2:1));if(c=='\"')result+='\\';result+=c;slashes=0;}return result+new string('\\',slashes*2)+"\"";}
    [STAThread]static int Main(string[] args){
        UpdatePlan plan=null;string error=null;int result=1;
        try{
            if(args.Length!=2)throw new IOException("更新参数无效。");
            var recovery=args[0]=="--recover";var recoveryPlan=args[0]=="--recover-plan";if(!recovery&&!recoveryPlan&&args[0]!="--apply")throw new IOException("更新参数无效。");
            if(!recovery){plan=Read<UpdatePlan>(args[1]);log=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1])),"update.log");}
            var root=Path.GetFullPath(recovery?args[1]:plan.target).TrimEnd('\\');if(plan!=null)plan.target=root;
            using(var gate=new Mutex(false,UpdateGate.Name(root))){bool entered=false;try{try{entered=gate.WaitOne(120000);}catch(AbandonedMutexException){entered=true;}if(!entered)throw new IOException("另一项更新正在执行。");if(!recovery)WaitForExit(plan);if(recovery||recoveryPlan)Recover(root);else Apply(plan);result=0;}finally{if(entered)gate.ReleaseMutex();}}
        }catch(Exception ex){error=ex.Message;try{Log(ex.ToString());}catch{}}
        if(plan!=null&&plan.restart)try{Process.Start(new ProcessStartInfo(Child(plan.target,"Inkstone.exe"),string.Join(" ",(plan.restartArguments??new string[0]).Select(Quote).ToArray())){UseShellExecute=false});}catch(Exception ex){error=(error??"")+"\n重启未完成："+ex.Message;result=1;}
        if(error!=null&&(plan==null||!plan.silent))MessageBox.Show(error,"墨阅更新",MessageBoxButtons.OK,MessageBoxIcon.Information);
        return result;
    }
}
