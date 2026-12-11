using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace InkstoneSetup {
internal static class Setup {
    internal const string Marker = ".inkstone-install";
    internal const string Manifest = ".inkstone-files.txt";
    internal const string ProductKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Inkstone";
    internal const string ProgId = "Inkstone.Markdown";
    internal static bool Online { get { return Assembly.GetExecutingAssembly().GetManifestResourceNames().Contains("online-components"); } }
    internal static string DefaultTarget { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Inkstone"); } }
    [STAThread] private static int Main(string[] args) {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        if (!Environment.Is64BitOperatingSystem) { MessageBox.Show("墨阅需要 64 位 Windows 10/11。", "墨阅安装"); return 1; }
        string target = ReadArg(args, "--target") ?? RegisteredTarget() ?? DefaultTarget;
        bool silent = args.Contains("--silent"), register = !args.Contains("--no-register");
        if (silent) { try { Install(target, register, delegate(int p, string s) {}); return 0; } catch(Exception ex) { File.WriteAllText(Path.Combine(Path.GetTempPath(), "Inkstone-setup-error.txt"), ex.ToString()); return 1; } }
        Application.Run(new SetupForm(target, register)); return 0;
    }
    internal static string ReadArg(string[] args, string key) { int i=Array.IndexOf(args,key); return i>=0 && i+1<args.Length ? args[i+1] : null; }
    internal static string RegisteredTarget() { using(var key=Registry.CurrentUser.OpenSubKey(ProductKey)) return key==null?null:key.GetValue("InstallLocation") as string; }
    internal static bool HasWebView() {
        const string guid="{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        foreach(var hive in new[]{Registry.CurrentUser, Registry.LocalMachine}) foreach(var prefix in new[]{@"Software\Microsoft\EdgeUpdate\Clients\",@"Software\WOW6432Node\Microsoft\EdgeUpdate\Clients\"})
            using(var key=hive.OpenSubKey(prefix+guid)) { Version v; if(key!=null && Version.TryParse(key.GetValue("pv") as string,out v) && v>new Version(0,0,0,0)) return true; }
        return false;
    }
    internal static void Install(string requested, bool register, Action<int,string> report) {
        string target=Path.GetFullPath(requested).TrimEnd(Path.DirectorySeparatorChar);
        if(target.Length<5 || target==Path.GetPathRoot(target).TrimEnd('\\')) throw new IOException("请选择独立的程序文件夹。");
        if(Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any() && !ValidMarker(target)) throw new IOException("此文件夹已有其他文件。请选择空文件夹，或原有的墨阅安装目录。");
        if(Directory.Exists(target) && (File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0) throw new IOException("安装目录不能是链接或挂载点。");
        var existing=Path.Combine(target,"Inkstone.exe");
        if(File.Exists(existing)) {
            var old=FileVersionInfo.GetVersionInfo(existing).FileVersion; Version version;
            if(Version.TryParse(old,out version) && version>Version.Parse(BuildInfo.Version+".0")) throw new IOException("已安装的版本更新，已阻止降级安装。");
            var deadline=DateTime.UtcNow.AddSeconds(12);
            while(true) { try { using(var file=File.Open(existing,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){} break; } catch(IOException) { if(DateTime.UtcNow>deadline)throw new IOException("请先保存文档并关闭所有墨阅窗口，然后重试安装。"); Thread.Sleep(300); } }
        }
        report(2,"检查本地阅读环境…");
        if(!Online&&!HasWebView()) {
            var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("webview2");
            if(resource==null)throw new IOException("缺少 WebView2 Runtime，请使用包含离线运行环境的完整安装包。");
            var runtime=Path.Combine(Path.GetTempPath(),"Inkstone-WebView2-"+Guid.NewGuid().ToString("N")+".exe");
            try { using(resource)using(var file=File.Create(runtime))resource.CopyTo(file);
                using(var p=Process.Start(new ProcessStartInfo(runtime,"/silent /install"){UseShellExecute=false,CreateNoWindow=true})) { if(!p.WaitForExit(300000))throw new IOException("WebView2 安装超时，请重试。"); }
                if(!HasWebView())throw new IOException("WebView2 Runtime 安装未完成，请检查系统安装权限。");
            } finally { try { File.Delete(runtime); }catch{} }
        }
        Directory.CreateDirectory(target);
        bool upgrading=ValidMarker(target);
        var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var hashFile=Path.Combine(target,".inkstone-hashes.txt");
        if(upgrading&&File.Exists(hashFile))foreach(var line in File.ReadAllLines(hashFile)){var parts=line.Split('|');if(parts.Length==2)hashes[parts[0]]=parts[1];}
        var installed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var previous=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(ValidMarker(target) && File.Exists(Path.Combine(target,Manifest))) foreach(var line in File.ReadAllLines(Path.Combine(target,Manifest)))previous.Add(line);
        var previousHashes=new Dictionary<string,string>(hashes,StringComparer.OrdinalIgnoreCase);
        var staging=Path.Combine(Path.GetTempPath(),"Inkstone-Setup-"+Guid.NewGuid().ToString("N"));
        try {
            report(4,"正在解压离线组件，请稍候…");
            OnlineReport=delegate(int percent,string message){report(4+Math.Max(0,percent)*50/100,message);};
            var content=ExtractPayload(staging);
            report(Online?58:7,Online?"运行组件将在首次启动时按需准备。":"检查共享运行库，准备完整离线备用环境…");
            var runtimeFiles=Online?RuntimeSupport.PreservePreparedRuntime(target):RuntimeSupport.Provision(target,content,Assembly.GetExecutingAssembly().GetManifestResourceStream("desktopRuntime"),Assembly.GetExecutingAssembly().GetManifestResourceStream("decoder"));
            foreach(var relative in runtimeFiles){installed.Add(relative);hashes[relative]=FileHash(SafeChild(target,relative));}
            var files=Directory.GetFiles(content,"*",SearchOption.AllDirectories);
            int i=0;
            foreach(var source in files) {
                var rel=source.Substring(content.Length+1);
                var destination=SafeChild(target,rel);Directory.CreateDirectory(Path.GetDirectoryName(destination));
                // Reject junctions inside an existing installation before copying files.
                var check=Path.GetDirectoryName(destination);while(check.Length>=target.Length){if(Directory.Exists(check)&&(File.GetAttributes(check)&FileAttributes.ReparsePoint)!=0)throw new IOException("安装目录含链接，已停止写入。");if(check==target)break;check=Path.GetDirectoryName(check);}
                string oldHash;
                if(upgrading&&File.Exists(destination)&&rel.StartsWith("Samples\\",StringComparison.OrdinalIgnoreCase)&&(!hashes.TryGetValue(rel,out oldHash)||oldHash!=FileHash(destination))){
                    if(!hashes.ContainsKey(rel))hashes[rel]=FileHash(source);
                    installed.Add(rel);continue;
                }
                File.Copy(source,destination,true);
                hashes[rel]=FileHash(destination);
                installed.Add(rel); report((Online?60:10)+(++i*(Online?32:82)/files.Length),Online?"正在安装墨阅核心程序…":"正在安装墨阅与本地转换组件…");
            }
            if(Online)foreach(var file in OnDemandComponents.PreservePandoc(target)){var relative=file.Substring(target.Length+1);installed.Add(relative);hashes[relative]=FileHash(file);}
        } finally {
            OnlineReport=null;
            // Only remove the unique temporary directory created by this setup process.
            var tempRoot=Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\')+"\\";
            if(Path.GetFullPath(staging).StartsWith(tempRoot+"Inkstone-Setup-",StringComparison.OrdinalIgnoreCase))try{if(Directory.Exists(staging))Directory.Delete(staging,true);}catch{}
        }
        File.WriteAllText(Path.Combine(target,Marker),"INKSTONE-1\n"+(register?"registered":"isolated"));
        File.WriteAllLines(hashFile,hashes.Select(p=>p.Key+"|"+p.Value).ToArray());
        installed.Add(Marker);installed.Add(Manifest);installed.Add(".inkstone-hashes.txt");File.WriteAllLines(Path.Combine(target,Manifest),installed.OrderBy(s=>s).ToArray());
        // Remove only obsolete, unchanged files owned by the previous package.
        foreach(var relative in previous.Where(s=>!installed.Contains(s))) {
            var obsolete=RuntimeSupport.Child(target,relative);string expected;
            if(File.Exists(obsolete)&&previousHashes.TryGetValue(relative,out expected)&&FileHash(obsolete)==expected) {
                File.Delete(obsolete);
                var parent=Path.GetDirectoryName(obsolete);
                while(parent.StartsWith(target+"\\",StringComparison.OrdinalIgnoreCase)&&Directory.Exists(parent)&&!Directory.EnumerateFileSystemEntries(parent).Any()) {
                    if((File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)break;
                    Directory.Delete(parent);parent=Path.GetDirectoryName(parent);
                }
            }
        }
        if(register) { report(95,"创建快捷方式和文件打开入口…");Register(target); }
        report(100,"安装完成");
    }
    private static string ExtractPayload(string staging) {
        Directory.CreateDirectory(staging);
        if(Online) {
            var catalogue=OnDemandComponents.Read(Assembly.GetExecutingAssembly().GetManifestResourceStream("online-components"));
            if(catalogue.version!=BuildInfo.Version)throw new IOException("安装组件版本不匹配。");
            var archiveFile=Path.Combine(staging,"core.zip");var directory=Path.Combine(staging,"content");
            // Capture the thread-local callback before parallel download workers report progress.
            var report=OnlineReport;
            OnDemandComponents.Download(OnDemandComponents.Find(catalogue,"core"),archiveFile,delegate(int percent,string message){if(report!=null)report(percent,message);},CancellationToken.None);
            OnDemandComponents.ExtractZip(archiveFile,directory);return directory;
        }
        string archive=Path.Combine(staging,"payload.7z"),decoder=Path.Combine(staging,"7zr.exe"),content=Path.Combine(staging,"content");
        foreach(var item in new[]{new[]{"payload",archive},new[]{"decoder",decoder}})
            using(var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream(item[0])) {
                if(resource==null)throw new IOException("安装包缺少离线组件，请重新下载安装程序。");
                using(var output=File.Create(item[1]))resource.CopyTo(output);
            }
        var start=new ProcessStartInfo(decoder,"x \""+archive+"\" -o\""+content+"\" -y -bso0 -bsp0"){UseShellExecute=false,CreateNoWindow=true};
        using(var process=Process.Start(start)) {
            if(!process.WaitForExit(300000)){try{process.Kill();process.WaitForExit();}catch{}throw new IOException("离线组件解压超时，请重试安装。");}
            if(process.ExitCode!=0)throw new IOException("离线组件校验或解压失败，请重新下载安装包。");
        }
        if(!File.Exists(Path.Combine(content,"Inkstone.exe")))throw new IOException("安装包中的程序文件不完整。");
        return content;
    }
    [ThreadStatic]private static Action<int,string> OnlineReport;
    internal static bool ValidMarker(string target) { var path=Path.Combine(target,Marker);return File.Exists(path)&&File.ReadAllText(path).StartsWith("INKSTONE-1\n",StringComparison.Ordinal); }
    internal static string FileHash(string path){using(var stream=File.OpenRead(path))using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","");}
    internal static string SafeChild(string root,string relative) {
        if(Path.IsPathRooted(relative))throw new IOException("安装文件路径无效。");
        var full=Path.GetFullPath(Path.Combine(root,relative));if(!full.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("安装文件超出目标目录。");return full;
    }
    private static void Register(string target) {
        string exe=Path.Combine(target,"Inkstone.exe"),icon=exe+",0";
        FileAssociations.Register(Registry.CurrentUser,exe);
        using(var key=Registry.CurrentUser.CreateSubKey(ProductKey)) {
            key.SetValue("DisplayName","墨阅 Markdown");key.SetValue("DisplayVersion",BuildInfo.Version);key.SetValue("Publisher","墨阅 Markdown");key.SetValue("InstallLocation",target);key.SetValue("DisplayIcon",icon);
            key.SetValue("UninstallString","\""+Path.Combine(target,"Uninstall.exe")+"\"");key.SetValue("NoModify",1);key.SetValue("NoRepair",1);
        }
        Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"墨阅 Markdown.lnk"),exe,target);
        var menu=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"墨阅 Markdown");Directory.CreateDirectory(menu);
        Shortcut(Path.Combine(menu,"墨阅 Markdown.lnk"),exe,target);Shortcut(Path.Combine(menu,"卸载墨阅.lnk"),Path.Combine(target,"Uninstall.exe"),target);
        SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
    }
    private static void Shortcut(string path,string executable,string target){dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));dynamic link=shell.CreateShortcut(path);link.TargetPath=executable;link.WorkingDirectory=target;link.IconLocation=executable+",0";link.Save();Marshal.FinalReleaseComObject(link);Marshal.FinalReleaseComObject(shell);}
    [DllImport("shell32.dll")]private static extern void SHChangeNotify(uint a,uint b,IntPtr c,IntPtr d);
}

internal sealed class SetupForm:Form {
    private TextBox target;private Button install,browse;private Label status;private ProgressBar progress;private CheckBox launch,setDefault;private bool active,complete,launched,defaultApplied;private bool register;
    private readonly Func<string,bool> makeDefault;private readonly Action openDefaultSettings;
    internal SetupForm(string directory,bool register):this(directory,register,FileAssociations.TryMakeDefault,FileAssociations.OpenSettings){}
    internal SetupForm(string directory,bool register,Func<string,bool> makeDefault,Action openDefaultSettings) {
        this.makeDefault=makeDefault;this.openDefaultSettings=openDefaultSettings;
        this.register=register;Text="安装墨阅 Markdown";ClientSize=new Size(610,375);FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;StartPosition=FormStartPosition.CenterScreen;Font=new Font("Microsoft YaHei UI",10);BackColor=Color.FromArgb(245,247,245);
        Icon=Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        using(var logoStream=Assembly.GetExecutingAssembly().GetManifestResourceStream("logo")){if(logoStream!=null)using(var logo=Image.FromStream(logoStream)){Controls.Add(new PictureBox{Image=new Bitmap(logo),SizeMode=PictureBoxSizeMode.Zoom,Location=new Point(24,22),Size=new Size(72,72)});}}
        var title=new Label{Text="墨阅 Markdown",Font=new Font(Font.FontFamily,23,FontStyle.Bold),ForeColor=Color.FromArgb(25,63,52),AutoSize=true,Location=new Point(108,24)};Controls.Add(title);
        Controls.Add(new Label{Text="阅读、编辑与导出 · "+BuildInfo.Version,AutoSize=true,ForeColor=Color.FromArgb(102,122,109),Location=new Point(111,75)});
        Controls.Add(new Label{Text="安装位置（为当前用户安装，无需管理员权限）",AutoSize=true,Location=new Point(30,119)});
        target=new TextBox{Text=directory,Location=new Point(30,148),Size=new Size(455,29)};Controls.Add(target);
        browse=new Button{Text="浏览…",Location=new Point(495,146),Size=new Size(85,30)};browse.Click+=delegate{using(var dialog=new FolderBrowserDialog{SelectedPath=target.Text,Description="选择墨阅安装文件夹"})if(dialog.ShowDialog(this)==DialogResult.OK)target.Text=Path.Combine(dialog.SelectedPath,"Inkstone");};Controls.Add(browse);
        status=new Label{Text=Setup.Online?"安装时联网下载核心程序；阅读环境和 Word 组件在需要时下载。":"附带本地转换组件和离线阅读环境，升级保留文档与设置。",Location=new Point(30,195),Size=new Size(550,44)};Controls.Add(status);
        progress=new ProgressBar{Location=new Point(30,242),Size=new Size(550,7)};Controls.Add(progress);
        setDefault=new CheckBox{Text="安装后尝试设为 .md 默认程序（未生效时需确认）",Checked=register,Visible=register,AutoSize=true,Location=new Point(30,270)};Controls.Add(setDefault);
        setDefault.CheckedChanged+=delegate{if(complete)UpdateCompletionStatus();};
        launch=new CheckBox{Text="安装完成后启动墨阅",Checked=true,AutoSize=true,Location=new Point(30,319)};Controls.Add(launch);
        install=new Button{Text="开始安装",Location=new Point(456,309),Size=new Size(124,38),BackColor=Color.FromArgb(20,125,112),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};install.Click+=InstallClick;Controls.Add(install);
        FormClosing+=delegate(object s,FormClosingEventArgs e){if(active)e.Cancel=true;};
    }
    private async void InstallClick(object sender,EventArgs e) {
        if(complete){FinishInstall();return;}active=true;install.Enabled=browse.Enabled=target.Enabled=launch.Enabled=setDefault.Enabled=false;
        try {
            var directory=target.Text;var wantsDefault=register&&setDefault.Checked;
            await Task.Run(()=>{Setup.Install(directory,register,(p,s)=>BeginInvoke(new Action(()=>{progress.Value=Math.Min(100,p);status.Text=s;})));if(wantsDefault)BeginInvoke(new Action(()=>{status.Text="正在设置并检查 .md 实际默认打开方式…";}));PrepareDefaultAssociation(directory,wantsDefault);});
            complete=true;UpdateCompletionStatus();install.Text="完成";
        }catch(Exception ex){status.Text="安装未完成："+ex.Message;MessageBox.Show(this,ex.Message,"安装未完成",MessageBoxButtons.OK,MessageBoxIcon.Error);browse.Enabled=target.Enabled=true;}
        finally{active=false;install.Enabled=launch.Enabled=true;setDefault.Enabled=!complete;}
    }
    internal void PrepareDefaultAssociation(string directory,bool requested) {
        defaultApplied=false;
        if(register&&requested)try{defaultApplied=makeDefault(Path.Combine(directory,"Inkstone.exe"));}catch{defaultApplied=false;}
    }
    private void UpdateCompletionStatus() {
        status.Text=register&&setDefault.Checked?(defaultApplied?"安装完成。已确认 .md 默认使用墨阅打开。":"安装完成。.md 默认关联尚未生效，点击“完成”后在 Windows 设置中确认使用墨阅。"):"安装完成。点击“完成”结束安装。";
    }
    private void FinishInstall() {
        // Keep failures in post-install actions separate from installation status.
        if(launch.Checked&&!launched)try { Process.Start(new ProcessStartInfo(Path.Combine(target.Text,"Inkstone.exe")){UseShellExecute=true});launched=true; }
        catch(Exception ex) { MessageBox.Show(this,"墨阅已安装，但未能启动："+ex.Message,"安装完成",MessageBoxButtons.OK,MessageBoxIcon.Information); }
        // Request Settings after starting the application so it can take focus.
        if(register&&setDefault.Checked&&!defaultApplied) {
            try { openDefaultSettings(); }
            catch(Exception ex) { status.Text="墨阅已安装，默认打开方式尚未设置。";MessageBox.Show(this,"无法打开 Windows 默认应用设置："+ex.Message+"\n\n可右键 .md 文件 → 打开方式 → 墨阅 Markdown，并选择始终使用。","设置默认打开方式",MessageBoxButtons.OK,MessageBoxIcon.Information);return; }
        }
        Close();
    }
}
}
