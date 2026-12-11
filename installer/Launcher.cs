using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using InkstoneSetup;

internal static class Launcher {
    internal static string Quote(string argument) {
        var result="\"";var backslashes=0;
        foreach(var c in argument){if(c=='\\'){backslashes++;continue;}if(c=='\"')result+=new string('\\',backslashes*2+1)+c;else result+=new string('\\',backslashes)+c;backslashes=0;}
        return result+new string('\\',backslashes*2)+"\"";
    }
    [STAThread]private static int Main(string[] args) {
        Application.EnableVisualStyles();
        var app=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        try {
            if(RecoverPending(app,args))return 0;
            int result=Run(app,args,false);
            uint error=unchecked((uint)result);
            if((error&0xffffff00u)==0x80008000u||error==0xc0000135u||error==0xc000007bu) {
                result=Run(app,args,true);
            }
            return result;
        }catch(Exception ex){
            if(args.Contains("--verify")||args.Contains("--verify-modes")||args.Contains("--runtime-probe")){Console.Error.WriteLine(ex);return 1;}
            MessageBox.Show(ex.Message,"墨阅运行环境未就绪",MessageBoxButtons.OK,MessageBoxIcon.Error);return 1;
        }
    }
    private static string Resolve(string app,bool forcePrivate) {
        using(var gate=new Mutex(false,@"Local\InkstoneRuntime-"+RuntimeSupport.Hash(Path.Combine(app,"Inkstone.App.exe")).Substring(0,16))) {
            bool entered=false;
            try{try{entered=gate.WaitOne(300000);}catch(AbandonedMutexException){entered=true;}if(!entered)throw new IOException("运行环境正在准备，请稍后重试。");var runtime=OnDemandPreparation.Resolve(app,forcePrivate);RuntimeSupport.RegisterPreparedRuntime(app,runtime);return runtime;}
            finally{if(entered)gate.ReleaseMutex();}
        }
    }
    private static int Run(string app,string[] args,bool forcePrivate) {
        Process process;
        using(var gate=new Mutex(false,UpdateGate.Name(app))){bool entered=false;try{try{entered=gate.WaitOne(120000);}catch(AbandonedMutexException){entered=true;}if(!entered)throw new IOException("正在更新墨阅，请稍后重试。");var runtime=Resolve(app,forcePrivate);process=Process.Start(RuntimeSupport.Start(Path.Combine(app,"Inkstone.App.exe"),string.Join(" ",args.Select(Quote).ToArray()),runtime));}finally{if(entered)gate.ReleaseMutex();}}
        using(process){process.WaitForExit();return process.ExitCode;}
    }
    private static bool RecoverPending(string app,string[] args) {
        bool pending;
        using(var gate=new Mutex(false,UpdateGate.Name(app))){bool entered=false;try{try{entered=gate.WaitOne(120000);}catch(AbandonedMutexException){entered=true;}if(!entered)throw new IOException("正在更新墨阅，请稍后重试。");pending=File.Exists(RuntimeSupport.Child(app,".inkstone-update\\pending.json"));}finally{if(entered)gate.ReleaseMutex();}}
        if(!pending)return false;
        string source=RuntimeSupport.Child(app,"Inkstone.Updater.exe"),folder=Path.Combine(Path.GetTempPath(),"Inkstone-Recovery-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var helper=Path.Combine(folder,"Inkstone.Updater.exe");
        File.Copy(source,helper);if(RuntimeSupport.Hash(source)!=RuntimeSupport.Hash(helper))throw new IOException("恢复组件校验失败。");
        var plan=Path.Combine(folder,"recovery.json");using(var self=Process.GetCurrentProcess())File.WriteAllText(plan,new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new{target=app,parentId=self.Id,parentStarted=self.StartTime.ToUniversalTime().Ticks,restart=true,restartArguments=args,silent=false}));
        Process.Start(new ProcessStartInfo(helper,"--recover-plan "+Quote(plan)){UseShellExecute=false,CreateNoWindow=true});
        // Exit before restoring Inkstone.exe so our own executable is not locked.
        return true;
    }
}
