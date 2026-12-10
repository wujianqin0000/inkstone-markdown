using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Uninstall {
    private const string Marker=".inkstone-install", Manifest=".inkstone-files.txt";
    [STAThread]private static int Main(string[] args){
        Application.EnableVisualStyles();bool silent=args.Contains("--silent");
        try {
            if(args.Length>1&&args[0]=="--cleanup")return Cleanup(args[1],silent);
            string root=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            Validate(root);
            if(!silent&&MessageBox.Show("卸载墨阅 Markdown？\n\n个人文档、设置和额外放入安装目录的文件会保留。","卸载墨阅",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return 0;
            string helper=Path.Combine(Path.GetTempPath(),"Inkstone-Uninstall-"+Guid.NewGuid().ToString("N")+".exe");File.Copy(Assembly.GetExecutingAssembly().Location,helper);
            var start=new ProcessStartInfo(helper,"--cleanup \""+root+"\""+(silent?" --silent":"")){UseShellExecute=false,CreateNoWindow=true};Process.Start(start);return 0;
        }catch(Exception ex){if(!silent)MessageBox.Show(ex.Message,"卸载未完成");return 1;}
    }
    private static void Validate(string root){
        root=Path.GetFullPath(root).TrimEnd('\\');if(root.Length<5||!File.Exists(Path.Combine(root,Marker))||!File.ReadAllText(Path.Combine(root,Marker)).StartsWith("INKSTONE-1\n")||!File.Exists(Path.Combine(root,Manifest)))throw new IOException("此目录不是有效的墨阅安装目录，已停止卸载。");
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException("安装目录是链接，已停止卸载。");
    }
    private static int Cleanup(string root,bool silent){
        Thread.Sleep(800);root=Path.GetFullPath(root).TrimEnd('\\');Validate(root);
        var marker=File.ReadAllText(Path.Combine(root,Marker));var lines=File.ReadAllLines(Path.Combine(root,Manifest));
        var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var hashFile=Path.Combine(root,".inkstone-hashes.txt");if(File.Exists(hashFile))foreach(var line in File.ReadAllLines(hashFile)){var parts=line.Split('|');if(parts.Length==2)hashes[parts[0]]=parts[1];}
        string exe=Path.Combine(root,"Inkstone.exe");if(File.Exists(exe)){try{using(var file=File.Open(exe,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){} }catch{throw new IOException("请先保存文档并关闭所有墨阅窗口，再卸载。");}}
        foreach(var relative in lines){
            if(Path.IsPathRooted(relative))throw new IOException("卸载清单路径无效。");var file=Path.GetFullPath(Path.Combine(root,relative));
            if(!file.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("卸载清单超出安装目录。");
            var parent=Path.GetDirectoryName(file);while(parent.Length>=root.Length){if(Directory.Exists(parent)&&(File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)throw new IOException("目录含链接，已停止卸载。");if(parent==root)break;parent=Path.GetDirectoryName(parent);}
        }
        // Remove only package-owned files. User documents and the separate data folder remain intact.
        foreach(var relative in lines.Where(s=>s!=Marker&&s!=Manifest)){var file=Path.GetFullPath(Path.Combine(root,relative));if(File.Exists(file)){
            if(relative.StartsWith("Samples\\",StringComparison.OrdinalIgnoreCase)){string expected;if(!hashes.TryGetValue(relative,out expected))continue;using(var stream=File.OpenRead(file))using(var hash=SHA256.Create())if(BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","")!=expected)continue;}
            File.Delete(file);
        }}
        if(marker.Contains("registered")){
            const string product=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Inkstone";
            bool owns=false;using(var key=Registry.CurrentUser.OpenSubKey(product))owns=key!=null&&string.Equals(key.GetValue("InstallLocation") as string,root,StringComparison.OrdinalIgnoreCase);
            if(owns){Registry.CurrentUser.DeleteSubKeyTree(product,false);Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\Inkstone.Markdown",false);Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\Applications\Inkstone.exe",false);
                foreach(var ext in new[]{".md",".markdown"})using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Classes\"+ext+@"\OpenWithProgids",true))if(key!=null)key.DeleteValue("Inkstone.Markdown",false);
                var desktop=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"墨阅 Markdown.lnk");if(File.Exists(desktop))File.Delete(desktop);
                var menu=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"墨阅 Markdown");foreach(var name in new[]{"墨阅 Markdown.lnk","卸载墨阅.lnk"}){var file=Path.Combine(menu,name);if(File.Exists(file))File.Delete(file);}if(Directory.Exists(menu)&&!Directory.EnumerateFileSystemEntries(menu).Any())Directory.Delete(menu);
            }
        }
        File.Delete(Path.Combine(root,Manifest));File.Delete(Path.Combine(root,Marker));
        foreach(var dir in Directory.GetDirectories(root,"*",SearchOption.AllDirectories).OrderByDescending(s=>s.Length))if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0&&!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
        if(!Directory.EnumerateFileSystemEntries(root).Any())Directory.Delete(root);
        if(!silent)MessageBox.Show("墨阅已卸载。个人文档和设置已保留。","卸载完成");return 0;
    }
}
