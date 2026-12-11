using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal static class RetryChecks {
    static readonly List<string> checks=new List<string>();
    static void Check(bool value,string name){if(!value)throw new Exception(name);checks.Add(name);Console.WriteLine("PASS "+name);}
    static int Main(string[] args){
        Console.OutputEncoding=new UTF8Encoding(false);
        var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new IOException("Use a fresh fixture directory");Directory.CreateDirectory(root);
        var source=Path.Combine(root,"new.bin");File.WriteAllText(source,"new verified file content");
        var destination=Path.Combine(root,"temporary-lock.bin");File.WriteAllText(destination,"old file");
        var logs=new List<string>();var held=File.Open(destination,FileMode.Open,FileAccess.Read,FileShare.Read);
        var release=new Thread(delegate(){Thread.Sleep(550);held.Dispose();});release.Start();
        UpdateFiles.Copy(source,destination,logs.Add);release.Join();
        Check(File.ReadAllText(destination)==File.ReadAllText(source),"real Windows sharing lock clears and the same file operation succeeds automatically");
        Check(logs.Any(s=>s.StartsWith("FILE_RETRY "))&&logs.Any(s=>s.StartsWith("FILE_RETRY_SUCCEEDED ")),"transient replacement records retry and eventual success");
        Check(File.ReadAllText(source)=="new verified file content","replacement preserves its source throughout retries");

        var journal=Path.Combine(root,"journal.json");File.WriteAllText(journal,"old journal");logs.Clear();
        var journalLock=File.Open(journal,FileMode.Open,FileAccess.Read,FileShare.Read);
        release=new Thread(delegate(){Thread.Sleep(450);journalLock.Dispose();});release.Start();
        UpdateFiles.Text(journal,"new journal",logs.Add);release.Join();
        Check(File.ReadAllText(journal)=="new journal"&&logs.Any(s=>s.StartsWith("FILE_RETRY_SUCCEEDED ")),"atomic journal updates use the same bounded retry protection");

        var permanent=Path.Combine(root,"persistent-lock.bin");File.WriteAllText(permanent,"preserved old bytes");logs.Clear();
        var watch=Stopwatch.StartNew();bool failed=false;
        using(var locked=File.Open(permanent,FileMode.Open,FileAccess.Read,FileShare.Read)){
            try{UpdateFiles.Copy(source,permanent,logs.Add);}catch(IOException error){failed=error.InnerException!=null&&error.Message.Contains(permanent);}
            Check(File.ReadAllText(permanent)=="preserved old bytes","persistent lock never destroys the original file");
        }
        watch.Stop();
        Check(failed&&logs.Count(s=>s.StartsWith("FILE_RETRY "))==7&&logs.Any(s=>s.Contains("attempts=8")),"persistent lock stops after eight attempts with the original error and path");
        Check(watch.ElapsedMilliseconds>=6000&&watch.ElapsedMilliseconds<15000,"retry budget is finite rather than an unbounded update hang");

        int attempts=0;logs.Clear();
        UpdateFiles.Retry(delegate{if(++attempts<3)throw new IOException("Reported ReplaceFile error",unchecked((int)0x80070497));File.WriteAllText(Path.Combine(root,"1175-recovered.txt"),"success");},destination,"reported-1175",logs.Add);
        Check(attempts==3&&File.Exists(Path.Combine(root,"1175-recovered.txt")),"the exact reported Windows error 1175 is retried successfully");
        attempts=0;failed=false;
        try{UpdateFiles.Retry(delegate{attempts++;throw new IOException("Disk full",unchecked((int)0x80070070));},destination,"non-transient",logs.Add);}catch(IOException){failed=true;}
        Check(failed&&attempts==1,"permanent disk errors are not hidden by retries");

        var readOnly=Path.Combine(root,"readonly.bin");File.WriteAllText(readOnly,"read-only old bytes");File.SetAttributes(readOnly,FileAttributes.ReadOnly);logs.Clear();failed=false;
        try{try{UpdateFiles.Copy(source,readOnly,logs.Add);}catch(IOException){failed=true;}catch(UnauthorizedAccessException){failed=true;}
            Check(failed&&!logs.Any(s=>s.StartsWith("FILE_RETRY "))&&File.ReadAllText(readOnly)=="read-only old bytes","read-only protection is preserved and does not trigger pointless retries");
        }finally{File.SetAttributes(readOnly,FileAttributes.Normal);}
        using(var locked=File.Open(destination,FileMode.Open,FileAccess.Read,FileShare.Read)){logs.Clear();UpdateFiles.Copy(source,destination,logs.Add);}
        Check(!logs.Any(s=>s.StartsWith("FILE_RETRY ")),"an already-correct destination needs no replacement even while delete access is locked");
        Check(Directory.GetFiles(root,"*.tmp",SearchOption.AllDirectories).Length==0,"successful and failed attempts clean up their temporary files");
        File.WriteAllText(Path.Combine(root,"report.json"),new JavaScriptSerializer().Serialize(new{status="passed",checks=checks.ToArray(),persistentLockMilliseconds=watch.ElapsedMilliseconds}));
        return 0;
    }
}
