using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace InkstoneSetup {
internal static class FileAssociations {
    internal const string ProgId="Inkstone.Markdown", RegisteredName="墨阅 Markdown";
    internal const string CapabilitiesPath=@"Software\Inkstone\Capabilities";
    internal static string SettingsUri { get { return "ms-settings:defaultapps?registeredAppUser="+Uri.EscapeDataString(RegisteredName); } }
    private static string Command(string executable) { return "\""+Path.GetFullPath(executable)+"\" \"%1\""; }
    private static void Set(RegistryKey user,string path,string name,string value) { using(var key=user.CreateSubKey(path))key.SetValue(name,value,RegistryValueKind.String); }
    private static string Read(RegistryKey user,string path,string name) { using(var key=user.OpenSubKey(path))return key==null?null:key.GetValue(name) as string; }

    internal static void Register(RegistryKey user,string executable) {
        executable=Path.GetFullPath(executable);var icon=executable+",0";
        Set(user,@"Software\Classes\"+ProgId,"","Markdown 文档（墨阅）");
        Set(user,@"Software\Classes\"+ProgId+@"\DefaultIcon","",icon);
        Set(user,@"Software\Classes\"+ProgId+@"\shell\open\command","",Command(executable));
        Set(user,@"Software\Classes\Applications\Inkstone.exe","FriendlyAppName",RegisteredName);
        Set(user,@"Software\Classes\Applications\Inkstone.exe\shell\open\command","",Command(executable));
        Set(user,CapabilitiesPath,"ApplicationName",RegisteredName);
        Set(user,CapabilitiesPath,"ApplicationDescription","使用墨阅阅读、编辑 Markdown 文档，支持公式、流程图及 HTML、PDF、Word 导出。");
        Set(user,CapabilitiesPath,"ApplicationIcon",icon);
        foreach(var extension in new[]{".md",".markdown"}) {
            Set(user,@"Software\Classes\"+extension+@"\OpenWithProgids",ProgId,"");
            Set(user,@"Software\Classes\Applications\Inkstone.exe\SupportedTypes",extension,"");
            Set(user,CapabilitiesPath+@"\FileAssociations",extension,ProgId);
        }
        // Registration advertises support. Windows owns the user's default choice.
        Set(user,@"Software\RegisteredApplications",RegisteredName,CapabilitiesPath);
    }

    internal static bool Unregister(RegistryKey user,string executable) {
        if(!string.Equals(Read(user,@"Software\Classes\"+ProgId+@"\shell\open\command",""),Command(executable),StringComparison.OrdinalIgnoreCase))return false;
        user.DeleteSubKeyTree(@"Software\Classes\"+ProgId,false);
        if(string.Equals(Read(user,@"Software\Classes\Applications\Inkstone.exe\shell\open\command",""),Command(executable),StringComparison.OrdinalIgnoreCase))user.DeleteSubKeyTree(@"Software\Classes\Applications\Inkstone.exe",false);
        foreach(var extension in new[]{".md",".markdown"})using(var key=user.OpenSubKey(@"Software\Classes\"+extension+@"\OpenWithProgids",true))if(key!=null)key.DeleteValue(ProgId,false);
        if(Read(user,@"Software\RegisteredApplications",RegisteredName)==CapabilitiesPath) {
            using(var key=user.OpenSubKey(@"Software\RegisteredApplications",true))key.DeleteValue(RegisteredName,false);
            user.DeleteSubKeyTree(CapabilitiesPath,false);
        }
        return true;
    }

    internal static void OpenSettings() {
        try { Process.Start(new ProcessStartInfo(SettingsUri){UseShellExecute=true}); }
        catch { Process.Start(new ProcessStartInfo("ms-settings:defaultapps"){UseShellExecute=true}); }
    }
}
}
