using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

// Holds delete access only after the real updater starts publishing root files.
// Backups live in subdirectories, so they cannot trigger this watcher prematurely.
internal static class LockFixture {
    static int claimed;
    static FileStream held;
    static readonly object sync=new object();
    static int Main(string[] args){
        var root=Path.GetFullPath(args[0]);
        if(!File.Exists(Path.Combine(root,".inkstone-install")))throw new IOException("Fixture target must be an isolated installation");
        using(var watcher=new FileSystemWatcher(root,"*.tmp")){
            watcher.IncludeSubdirectories=false;
            watcher.Created+=delegate{
                if(Interlocked.CompareExchange(ref claimed,1,0)!=0)return;
                try{lock(sync){held=File.Open(Path.Combine(root,".inkstone-hashes.txt"),FileMode.Open,FileAccess.Read,FileShare.Read);}
                    File.WriteAllText(args[2],Process.GetCurrentProcess().Id.ToString());
                }catch(Exception error){File.WriteAllText(args[2],"ERROR "+error);}
            };
            watcher.EnableRaisingEvents=true;File.WriteAllText(args[1],"ready");
            var end=DateTime.UtcNow.AddSeconds(45);
            while(!File.Exists(args[3])&&DateTime.UtcNow<end)Thread.Sleep(10);
            watcher.EnableRaisingEvents=false;lock(sync){if(held!=null)held.Dispose();}
        }
        return 0;
    }
}
