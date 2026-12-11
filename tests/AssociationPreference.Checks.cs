using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using InkstoneSetup;

internal static class AssociationPreferenceChecks {
    static readonly List<string> checks=new List<string>();
    static void Check(bool value,string message){if(!value)throw new Exception(message);checks.Add(message);Console.WriteLine("PASS "+message);}
    static string Read(RegistryKey root,string path,string name=""){using(var key=root.OpenSubKey(path))return key==null?null:key.GetValue(name) as string;}
    static void Set(RegistryKey root,string path,string value,string name=""){using(var key=root.CreateSubKey(path))key.SetValue(name,value);}
    static T Field<T>(SetupForm form,string name){return (T)typeof(SetupForm).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);}
    static void Fill(SetupForm form,string name,object value){typeof(SetupForm).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(form,value);}
    static void SnapshotKey(RegistryKey root,string path,StringBuilder output){
        output.Append(path).Append('\n');using(var key=root.OpenSubKey(path)){
            if(key==null){output.Append("missing\n");return;}
            foreach(var name in key.GetValueNames().OrderBy(x=>x)){var value=key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);output.Append(name).Append('|').Append(key.GetValueKind(name)).Append('|').Append(new JavaScriptSerializer().Serialize(value)).Append('\n');}
            foreach(var child in key.GetSubKeyNames().OrderBy(x=>x))SnapshotKey(root,path+"\\"+child,output);
        }
    }
    static string ActualMdFingerprint(){var value=new StringBuilder();foreach(var path in new[]{@"Software\Classes\.md",@"Software\Classes\Inkstone.Markdown",@"Software\Classes\Applications\Inkstone.exe",@"Software\Inkstone\Capabilities",@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.md"})SnapshotKey(Registry.CurrentUser,path,value);using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value.ToString())));}
    static void FinishCase(string directory,bool registered,bool requested,bool applied,bool throwing){
        int attempts=0,settings=0;
        using(var form=new SetupForm(directory,registered,delegate(string executable){Interlocked.Increment(ref attempts);if(throwing)throw new IOException("controlled preference failure");return applied;},delegate{settings++;})){
            form.Show();Application.DoEvents();Field<CheckBox>(form,"launch").Checked=false;Field<CheckBox>(form,"setDefault").Checked=requested;
            var background=Task.Run(()=>form.PrepareDefaultAssociation(directory,requested));while(!background.IsCompleted){Application.DoEvents();Thread.Sleep(5);}background.GetAwaiter().GetResult();
            Fill(form,"complete",true);typeof(SetupForm).GetMethod("UpdateCompletionStatus",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(form,null);
            if(registered&&requested&&applied&&!throwing)Check(Field<Label>(form,"status").Text.Contains("已确认"),"completion shows success only after effective association verification");
            else if(registered&&requested)Check(Field<Label>(form,"status").Text.Contains("尚未生效"),"unsuccessful preference remains a successful installation with confirmation guidance");
            typeof(SetupForm).GetMethod("FinishInstall",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(form,null);
            Check(attempts==(registered&&requested?1:0)&&settings==(registered&&requested&&(!applied||throwing)?1:0),"finish routing registered="+registered+" requested="+requested+" applied="+applied+" throwing="+throwing);
        }
    }
    [STAThread]static int Main(string[] args){
        var output=Path.GetFullPath(args[0]);Directory.CreateDirectory(output);var directory=Path.Combine(output,"中文 程序");Directory.CreateDirectory(directory);var executable=Path.Combine(directory,"Inkstone.exe");File.Copy(Assembly.GetExecutingAssembly().Location,executable);
        var prefix=@"Software\Inkstone.AssociationPreferenceChecks\";var testPath=prefix+Guid.NewGuid().ToString("N");var before=ActualMdFingerprint();var effectiveBefore=FileAssociations.QueryCurrentDefault(".md");
        Action notify=delegate{};
        try {
            using(var user=Registry.CurrentUser.CreateSubKey(testPath+@"\empty")){
                FileAssociations.Register(user,executable);int notices=0;
                Check(FileAssociations.TryMakeDefault(user,executable,()=>Read(user,@"Software\Classes\.md"),()=>notices++),"unselected type receives a standard preferred ProgID and verifies success");
                Check(notices==1&&Read(user,@"Software\Classes\.md")==FileAssociations.ProgId,"successful registration notifies Shell exactly once");
                Check(Read(user,@"Software\Classes\.markdown")==null,"only the requested md default is changed");
                Check(FileAssociations.Unregister(user,executable,notify)&&Read(user,@"Software\Classes\.md")==null,"uninstall restores absence of the previous current-user preference");
            }
            using(var user=Registry.CurrentUser.CreateSubKey(testPath+@"\blocked")){
                Set(user,@"Software\Classes\.md","Other.Markdown");Set(user,@"Software\Classes\.md\OpenWithProgids","","Other.Markdown");Set(user,@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.md\UserChoice","Other.Markdown","ProgId");Set(user,@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.md\UserChoice","keep-hash","Hash");
                FileAssociations.Register(user,executable);int queries=0;
                Check(!FileAssociations.TryMakeDefault(user,executable,()=>{queries++;return "Other.Markdown";},notify),"an explicit effective user choice is never mistaken for automatic success");
                Check(Read(user,@"Software\Classes\.md")==FileAssociations.ProgId&&queries==4,"preferred write is distinct from bounded effective-default queries");
                Check(Read(user,@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.md\UserChoice","Hash")=="keep-hash","existing UserChoice and hash are untouched");
                Check(!FileAssociations.Unregister(user,Path.Combine(directory,"another.exe"),notify),"an unrelated installation cannot restore or remove preferences");
                FileAssociations.Unregister(user,executable,notify);Check(Read(user,@"Software\Classes\.md")=="Other.Markdown"&&Read(user,@"Software\Classes\.md\OpenWithProgids","Other.Markdown")=="","uninstall restores the prior preference and keeps other handlers");
            }
            using(var user=Registry.CurrentUser.CreateSubKey(testPath+@"\repeat")){
                Set(user,@"Software\Classes\.md","Original.Markdown");FileAssociations.Register(user,executable);
                Func<string> query=()=>Read(user,@"Software\Classes\.md");
                Check(FileAssociations.TryMakeDefault(user,executable,query,notify)&&FileAssociations.TryMakeDefault(user,executable,query,notify),"repeated installation retains a working preferred association");
                FileAssociations.Unregister(user,executable,notify);Check(Read(user,@"Software\Classes\.md")=="Original.Markdown","repeated attempts do not overwrite the original restore record");
            }
            using(var user=Registry.CurrentUser.CreateSubKey(testPath+@"\user-changed")){
                Set(user,@"Software\Classes\.md","Original.Markdown");FileAssociations.Register(user,executable);FileAssociations.TryMakeDefault(user,executable,()=>Read(user,@"Software\Classes\.md"),notify);
                Set(user,@"Software\Classes\.md","New.User.Preference");FileAssociations.Unregister(user,executable,notify);Check(Read(user,@"Software\Classes\.md")=="New.User.Preference","uninstall preserves a newer preference made after installation");
            }
            using(var user=Registry.CurrentUser.CreateSubKey(testPath+@"\already-selected")){
                Set(user,@"Software\Classes\.md","Other.Fallback");FileAssociations.Register(user,executable);int notices=0;
                Check(FileAssociations.TryMakeDefault(user,executable,()=>@"Applications\Inkstone.exe",()=>notices++)&&notices==0&&Read(user,@"Software\Classes\.md")=="Other.Fallback","already effective Open With handler requires no preference rewrite");
                Check(!FileAssociations.TryMakeDefault(user,executable,delegate{throw new COMException("controlled query error");},notify),"unknown effective association cannot report success");
                using(var readOnly=Registry.CurrentUser.OpenSubKey(testPath+@"\already-selected",false))Check(!FileAssociations.TryMakeDefault(readOnly,executable,()=>"Other.Fallback",notify),"registry write denial safely returns the confirmation route");
            }
            var id=Guid.NewGuid().ToString("N");var extension=".inkstone-check-"+id;var prog1="Inkstone.AssociationCheck."+id;var prog2=prog1+".Second";
            try {
                foreach(var prog in new[]{prog1,prog2})Set(Registry.CurrentUser,@"Software\Classes\"+prog+@"\shell\open\command","\""+executable+"\" \"%1\"");
                Set(Registry.CurrentUser,@"Software\Classes\"+extension,prog1);FileAssociations.NotifyShell();
                Check(FileAssociations.QueryCurrentDefault(extension)==prog1,"real Windows effective-default API recognizes an isolated new extension");
                Check(Task.Run(()=>FileAssociations.QueryCurrentDefault(extension)).GetAwaiter().GetResult()==prog1,"effective-default query works on installer background threads");
                Set(Registry.CurrentUser,@"Software\Classes\"+extension,prog2);FileAssociations.NotifyShell();
                Check(FileAssociations.QueryCurrentDefault(extension)==prog2,"real Windows query observes the changed preferred handler");
            }finally{foreach(var name in new[]{extension,prog1,prog2})Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\"+name,false);Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\"+extension,false);FileAssociations.NotifyShell();}
            Application.EnableVisualStyles();FinishCase(directory,true,true,true,false);FinishCase(directory,true,true,false,false);FinishCase(directory,true,false,false,false);FinishCase(directory,false,true,false,false);FinishCase(directory,true,true,false,true);
            Check(ActualMdFingerprint()==before&&FileAssociations.QueryCurrentDefault(".md")==effectiveBefore,"real md preference, application registration and user choice remain unchanged");
            File.WriteAllText(Path.Combine(output,"report.json"),new JavaScriptSerializer().Serialize(new{status="passed",checks,version="1.0.8",actualMdDefaultChanged=false,systemSettingsOpened=false,virtualMachineUsed=false,published=false}));return 0;
        } finally {if(testPath.StartsWith(prefix,StringComparison.Ordinal)&&testPath.Length==prefix.Length+32)Registry.CurrentUser.DeleteSubKeyTree(testPath,false);}
    }
}
