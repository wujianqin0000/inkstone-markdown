#if NET10_0_OR_GREATER
// Also compiled by the .NET Framework installer; keep this shared source C# 5 compatible.
#pragma warning disable CS8600, CS8602, CS8603, CS8604, CS8618
#endif
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using Microsoft.Win32;

namespace InkstoneSetup {
internal static class FileAssociations {
    internal const string ProgId="Inkstone.Markdown", RegisteredName="墨阅 Markdown";
    internal const string CapabilitiesPath=@"Software\Inkstone\Capabilities";
    private const string PreferredMdBackup=CapabilitiesPath+@"\PreferredMdBackup";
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

    [ComImport,Guid("4e530b0a-e611-4c77-a3ac-9031d022281b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAssociationRegistration {
        [PreserveSig]int QueryCurrentDefault([MarshalAs(UnmanagedType.LPWStr)]string extension,int type,int level,[MarshalAs(UnmanagedType.LPWStr)]out string association);
    }
    // Query the effective ShellExecute association, including the user's explicit choice.
    internal static string QueryCurrentDefault(string extension) {
        object instance=null;
        try {
            instance=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("591209c7-767b-42b2-9fba-44ee4615f2c7")));
            string association;return ((IAssociationRegistration)instance).QueryCurrentDefault(extension,0,1,out association)==0?association:null;
        }catch(COMException){return null;}
        finally{if(instance!=null&&Marshal.IsComObject(instance))Marshal.FinalReleaseComObject(instance);}
    }
    internal static void NotifyShell(){SHChangeNotify(0x08000000,0x2000,IntPtr.Zero,IntPtr.Zero);}
    [DllImport("shell32.dll")]private static extern void SHChangeNotify(uint eventId,uint flags,IntPtr item1,IntPtr item2);

    internal static bool IsEffectiveDefault(RegistryKey user,string executable,Func<string> query) {
        var selected=query();
        if(!string.Equals(selected,ProgId,StringComparison.OrdinalIgnoreCase)&&!string.Equals(selected,@"Applications\Inkstone.exe",StringComparison.OrdinalIgnoreCase))return false;
        return File.Exists(executable)&&string.Equals(Read(user,@"Software\Classes\"+selected+@"\shell\open\command",""),Command(executable),StringComparison.OrdinalIgnoreCase);
    }
    internal static bool IsDefault(string executable) {
        try{return IsEffectiveDefault(Registry.CurrentUser,executable,()=>QueryCurrentDefault(".md"));}
        catch(IOException){}catch(UnauthorizedAccessException){}catch(SecurityException){}catch(COMException){}
        return false;
    }
    private static void SetPreferredMd(RegistryKey user) {
        const string path=@"Software\Classes\.md";
        using(var extension=user.CreateSubKey(path)) {
            var current=extension.GetValue("",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if(current!=null&&extension.GetValueKind("")!=RegistryValueKind.String)throw new IOException("现有 Markdown 关联格式无法安全保存，请在 Windows 中确认。");
            using(var backup=user.CreateSubKey(PreferredMdBackup)) {
                // Keep the original preference across repeated installs/attempts. If another
                // application has since changed it, capture that newer preference instead.
                if(!string.Equals(current as string,ProgId,StringComparison.OrdinalIgnoreCase)||!Equals(backup.GetValue("Schema"),1)) {
                    backup.SetValue("HadValue",current!=null&&!string.Equals(current as string,ProgId,StringComparison.OrdinalIgnoreCase)?1:0,RegistryValueKind.DWord);
                    backup.SetValue("PreviousValue",current as string??"",RegistryValueKind.String);
                    backup.SetValue("Schema",1,RegistryValueKind.DWord);
                }
            }
            extension.SetValue("",ProgId,RegistryValueKind.String);
        }
    }
    internal static bool TryMakeDefault(string executable) {
        return TryMakeDefault(Registry.CurrentUser,executable,()=>QueryCurrentDefault(".md"),NotifyShell);
    }
    internal static bool TryMakeDefault(RegistryKey user,string executable,Func<string> query,Action notify) {
        try {
            if(!File.Exists(executable)||!string.Equals(Read(user,@"Software\Classes\"+ProgId+@"\shell\open\command",""),Command(executable),StringComparison.OrdinalIgnoreCase))return false;
            if(IsEffectiveDefault(user,executable,query))return true;
            SetPreferredMd(user);notify();
            for(int attempt=0;attempt<3;attempt++){if(IsEffectiveDefault(user,executable,query))return true;if(attempt<2)Thread.Sleep(150);}
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(SecurityException){}catch(COMException){}
        return false;
    }
    private static void RestorePreferredMd(RegistryKey user) {
        using(var backup=user.OpenSubKey(PreferredMdBackup))using(var extension=user.OpenSubKey(@"Software\Classes\.md",true)) {
            if(backup==null||extension==null||!Equals(backup.GetValue("Schema"),1)||!string.Equals(extension.GetValue("") as string,ProgId,StringComparison.OrdinalIgnoreCase))return;
            if(Equals(backup.GetValue("HadValue"),1)) {
                var previous=backup.GetValue("PreviousValue") as string;
                if(previous!=null&&!string.Equals(previous,ProgId,StringComparison.OrdinalIgnoreCase))extension.SetValue("",previous,RegistryValueKind.String);
            }else extension.DeleteValue("",false);
        }
    }

    internal static bool Unregister(RegistryKey user,string executable) {
        return Unregister(user,executable,NotifyShell);
    }
    internal static bool Unregister(RegistryKey user,string executable,Action notify) {
        if(!string.Equals(Read(user,@"Software\Classes\"+ProgId+@"\shell\open\command",""),Command(executable),StringComparison.OrdinalIgnoreCase))return false;
        RestorePreferredMd(user);
        user.DeleteSubKeyTree(@"Software\Classes\"+ProgId,false);
        if(string.Equals(Read(user,@"Software\Classes\Applications\Inkstone.exe\shell\open\command",""),Command(executable),StringComparison.OrdinalIgnoreCase))user.DeleteSubKeyTree(@"Software\Classes\Applications\Inkstone.exe",false);
        foreach(var extension in new[]{".md",".markdown"})using(var key=user.OpenSubKey(@"Software\Classes\"+extension+@"\OpenWithProgids",true))if(key!=null)key.DeleteValue(ProgId,false);
        if(Read(user,@"Software\RegisteredApplications",RegisteredName)==CapabilitiesPath) {
            using(var key=user.OpenSubKey(@"Software\RegisteredApplications",true))key.DeleteValue(RegisteredName,false);
            user.DeleteSubKeyTree(CapabilitiesPath,false);
        }
        notify();return true;
    }

    internal static void OpenSettings() {
        try { Process.Start(new ProcessStartInfo(SettingsUri){UseShellExecute=true}); }
        catch { Process.Start(new ProcessStartInfo("ms-settings:defaultapps"){UseShellExecute=true}); }
    }
}
}
