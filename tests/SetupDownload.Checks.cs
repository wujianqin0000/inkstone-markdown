using System;
using System.IO;
using System.Reflection;
using System.Threading;
using InkstoneSetup;

internal static class SetupDownloadChecks {
    [STAThread]static int Main(string[] args) {
        int original=Thread.CurrentThread.ManagedThreadId,workers=0,finished=0;
        Action<int,string> report=delegate(int p,string message){if(Thread.CurrentThread.ManagedThreadId!=original)Interlocked.Increment(ref workers);if(p==100)Interlocked.Exchange(ref finished,1);};
        typeof(Setup).GetField("OnlineReport",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,report);
        var extract=typeof(Setup).GetMethod("ExtractPayload",BindingFlags.NonPublic|BindingFlags.Static);
        var content=(string)extract.Invoke(null,new object[]{args[0]});
        if(workers==0||finished!=1||new FileInfo(Path.Combine(content,"payload.bin")).Length!=8*1024*1024)throw new Exception("Parallel setup progress or extraction failed");
        Console.WriteLine("PASS actual setup extraction receives worker progress and verifies the downloaded core ZIP");return 0;
    }
}
