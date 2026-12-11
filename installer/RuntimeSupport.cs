using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;

namespace InkstoneSetup {
internal static class RuntimeSupport {
    internal const string PrivateFolder=".runtime", SupportFolder=".runtime-support", ModeFile=".inkstone-runtime-mode";
    private static string Archive(string app) { return Child(app,SupportFolder+"\\desktop.7z"); }
    private static string Decoder(string app) { return Child(app,SupportFolder+"\\7zr.exe"); }
    internal static string Child(string root,string relative) {
        root=Path.GetFullPath(root).TrimEnd('\\');
        if(Path.IsPathRooted(relative))throw new IOException("运行组件路径无效。");
        var path=Path.GetFullPath(Path.Combine(root,relative));
        if(!path.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("运行组件路径超出安装目录。");
        for(var check=path;check.Length>=root.Length;check=Path.GetDirectoryName(check)) {
            if((File.Exists(check)||Directory.Exists(check))&&(File.GetAttributes(check)&FileAttributes.ReparsePoint)!=0)throw new IOException("运行组件目录含链接，请重新选择安装目录。");
            if(check==root)break;
        }
        return path;
    }
    internal static string Hash(string file) { using(var input=File.OpenRead(file))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant(); }
    private static bool X64(string executable) {
        try { using(var input=new BinaryReader(File.OpenRead(executable))){input.BaseStream.Position=60;var pe=input.ReadInt32();input.BaseStream.Position=pe;return input.ReadUInt32()==0x4550&&input.ReadUInt16()==0x8664;} }catch(IOException){return false;}
    }
    private static Version FrameworkVersion(string root,string name) {
        var folder=Path.Combine(root,"shared",name);if(!Directory.Exists(folder))return null;
        var minimum=Version.Parse(BuildInfo.RuntimeVersion);
        return Directory.GetDirectories(folder).Select(Path.GetFileName).Select(s=>{Version v;return Version.TryParse(s,out v)?v:null;}).Where(v=>v!=null&&v.Major==minimum.Major&&v.Minor==minimum.Minor&&v>=minimum).OrderByDescending(v=>v).FirstOrDefault();
    }
    internal static bool Compatible(string root) {
        try {
            if(string.IsNullOrWhiteSpace(root)||!X64(Path.Combine(root,"dotnet.exe")))return false;
            var core=FrameworkVersion(root,"Microsoft.NETCore.App");var desktop=FrameworkVersion(root,"Microsoft.WindowsDesktop.App");
            if(core==null||desktop==null||core<desktop)return false;
            return File.Exists(Path.Combine(root,"shared","Microsoft.NETCore.App",core.ToString(),"coreclr.dll"))&&File.Exists(Path.Combine(root,"shared","Microsoft.WindowsDesktop.App",desktop.ToString(),"PresentationFramework.dll"));
        }catch(Exception ex) { if(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException)return false;throw; }
    }
    internal static IEnumerable<string> GlobalRoots() {
        var roots=new List<string>{Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"),Environment.GetEnvironmentVariable("DOTNET_ROOT")};
        foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})using(var key=hive.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64")){if(key!=null)roots.Add(key.GetValue("InstallLocation") as string);}
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet"));
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".dotnet"));
        return roots.Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase);
    }
    internal static ProcessStartInfo Start(string executable,string arguments,string runtime) {
        var start=new ProcessStartInfo(executable,arguments){UseShellExecute=false,CreateNoWindow=true};
        start.EnvironmentVariables["DOTNET_ROOT"]=runtime;start.EnvironmentVariables["DOTNET_ROOT_X64"]=runtime;
        start.EnvironmentVariables["DOTNET_ROLL_FORWARD"]="LatestPatch";start.EnvironmentVariables["DOTNET_DISABLE_GUI_ERRORS"]="1";
        return start;
    }
    private static bool Probe(string executable,string root) {
        try { using(var process=Process.Start(Start(executable,"--runtime-probe",root))){if(!process.WaitForExit(20000)){try{process.Kill();}catch{}return false;}return process.ExitCode==0;} }
        catch(Exception ex){if(ex is IOException||ex is System.ComponentModel.Win32Exception)return false;throw;}
    }
    internal static List<string> Provision(string app,string staged,Stream runtime,Stream decoder) {
        Directory.CreateDirectory(Child(app,SupportFolder));
        CopyResource(runtime,Archive(app),BuildInfo.RuntimeSha256);CopyResource(decoder,Decoder(app),BuildInfo.DecoderSha256);
        var root=GlobalRoots().FirstOrDefault(candidate=>Compatible(candidate)&&Probe(Path.Combine(staged,"Inkstone.App.exe"),candidate));
        if(root==null)root=EnsurePrivate(app);
        WriteMode(app,root);
        return OwnedFiles(app,root);
    }
    private static void CopyResource(Stream source,string path,string expected) {
        if(source==null)throw new IOException("安装包缺少完整离线运行组件。");
        using(source)using(var output=File.Create(path))source.CopyTo(output);
        if(Hash(path)!=expected)throw new IOException("离线运行组件校验失败，请重新下载安装包。");
    }
    internal static string Resolve(string app,bool forcePrivate,Action<int,string> report=null,CancellationToken cancellation=default(CancellationToken)) {
        var root=forcePrivate?null:GlobalRoots().FirstOrDefault(candidate=>Compatible(candidate)&&Probe(Path.Combine(app,"Inkstone.App.exe"),candidate));
        if(root==null)root=EnsurePrivate(app,report,cancellation,forcePrivate);
        cancellation.ThrowIfCancellationRequested();
        WriteMode(app,root);return root;
    }
    private static void WriteMode(string app,string root) {
        try {
            var path=Child(app,ModeFile);var content=(string.Equals(root,Child(app,PrivateFolder),StringComparison.OrdinalIgnoreCase)?"private":"shared")+"\n"+root;
            if(!File.Exists(path)||File.ReadAllText(path)!=content)File.WriteAllText(path,content);
        }catch(Exception ex){if(!(ex is IOException)&&!(ex is UnauthorizedAccessException))throw;}
    }
    private static List<string> OwnedFiles(string app,string root) {
        var result=new List<string>{SupportFolder+"\\7zr.exe",ModeFile};
        if(File.Exists(Archive(app)))result.Add(SupportFolder+"\\desktop.7z");
        if(string.Equals(root,Child(app,PrivateFolder),StringComparison.OrdinalIgnoreCase)) {
            if(File.Exists(Child(root,".inkstone-ready")))result.Add(PrivateFolder+"\\.inkstone-ready");
            result.Add(PrivateFolder+"\\runtime-files.sha256");
            foreach(var line in File.ReadAllLines(Child(root,"runtime-files.sha256"))) {
                var parts=line.Split('|');if(parts.Length!=2)throw new IOException("运行组件清单无效。");
                result.Add(PrivateFolder+"\\"+parts[1].Replace('/', '\\'));
            }
        }
        return result;
    }
    private static bool RuntimeFilesValid(string root) {
        var manifest=Child(root,"runtime-files.sha256");if(!File.Exists(manifest))return false;
        try{foreach(var line in File.ReadAllLines(manifest)){var parts=line.Split('|');if(parts.Length!=2||!File.Exists(Child(root,parts[1]))||Hash(Child(root,parts[1]))!=parts[0])return false;}return new FileInfo(manifest).Length>0;}catch(IOException){return false;}
    }
    private static string EnsurePrivate(string app,Action<int,string> report=null,CancellationToken cancellation=default(CancellationToken),bool repair=false) {
        var root=Child(app,PrivateFolder);
        var ready=Child(root,".inkstone-ready");
        if(Compatible(root)&&File.Exists(Child(root,"runtime-files.sha256"))&&((!repair&&File.Exists(ready)&&File.ReadAllText(ready)==BuildInfo.RuntimeSha256)||RuntimeFilesValid(root))) {
            cancellation.ThrowIfCancellationRequested();if(!File.Exists(ready)||File.ReadAllText(ready)!=BuildInfo.RuntimeSha256)File.WriteAllText(ready,BuildInfo.RuntimeSha256);
            if(File.Exists(Archive(app)))File.Delete(Archive(app));return root;
        }
        if(!File.Exists(Archive(app))||Hash(Archive(app))!=BuildInfo.RuntimeSha256||!File.Exists(Decoder(app))||Hash(Decoder(app))!=BuildInfo.DecoderSha256) {
            if(!OnDemandComponents.Enabled(app))throw new IOException("本机缺少兼容运行环境，离线备用组件也不完整。请重新运行完整安装包进行修复。");
            OnDemandComponents.PrepareRuntime(app,report,cancellation);
            if(Hash(Archive(app))!=BuildInfo.RuntimeSha256||Hash(Decoder(app))!=BuildInfo.DecoderSha256)throw new IOException("按需运行组件与当前程序不兼容。");
        }
        var staging=Child(app,".runtime-prepare-"+Guid.NewGuid().ToString("N"));
        try {
            using(var process=Process.Start(new ProcessStartInfo(Decoder(app),"x \""+Archive(app)+"\" -o\""+staging+"\" -y -bso0 -bsp0"){UseShellExecute=false,CreateNoWindow=true})) {
                if(report!=null)report(-1,"正在解压并校验阅读运行环境…");
                OnDemandComponents.Wait(process,cancellation);
            }
            if(!Compatible(staging))throw new IOException("离线运行环境不完整。");
            var manifest=Child(staging,"runtime-files.sha256");
            foreach(var line in File.ReadAllLines(manifest)){
                cancellation.ThrowIfCancellationRequested();
                var parts=line.Split('|');if(parts.Length!=2||Hash(Child(staging,parts[1]))!=parts[0])throw new IOException("离线运行环境文件校验失败。");
            }
            Directory.CreateDirectory(root);
            if(File.Exists(ready))File.Delete(ready);
            foreach(var source in Directory.GetFiles(staging,"*",SearchOption.AllDirectories)){
                cancellation.ThrowIfCancellationRequested();
                var relative=source.Substring(staging.Length+1);var destination=Child(root,relative);Directory.CreateDirectory(Path.GetDirectoryName(destination));File.Copy(source,destination,true);
            }
            cancellation.ThrowIfCancellationRequested();File.WriteAllText(ready,BuildInfo.RuntimeSha256);
            File.Delete(Archive(app));return root;
        } finally { if(Directory.Exists(staging)){Child(app,Path.GetFileName(staging));Directory.Delete(staging,true);} }
    }
    internal static void RegisterPreparedRuntime(string app,string root) {
        OnDemandComponents.RegisterOwned(app,OwnedFiles(app,root).Select(file=>Child(app,file)).Where(File.Exists));
    }
    internal static List<string> PreservePreparedRuntime(string app) {
        var root=Child(app,PrivateFolder);
        if(Compatible(root)&&File.Exists(Child(root,"runtime-files.sha256")))return OwnedFiles(app,root).Where(file=>file!=SupportFolder+"\\desktop.7z"&&File.Exists(Child(app,file))).ToList();
        return new List<string>();
    }
}
}
