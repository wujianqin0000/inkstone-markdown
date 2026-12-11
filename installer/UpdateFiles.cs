using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

// Shared by forward updates, journal writes and rollback. Never retries a whole
// transaction: a prepared, flushed file stays intact until its atomic commit succeeds.
internal static class UpdateFiles {
    static readonly int[] Delays = { 100, 200, 400, 800, 1200, 1600, 2000 };

    static void Report(Action<string> log,string message) {
        if(log==null)return;
        try{log(message);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static bool Transient(Exception error,string path) {
        if(!(error is IOException)&&!(error is UnauthorizedAccessException))return false;
        var code=error.HResult&0xffff;
        if(code==5||code==32||code==33||code==1175||code==1176||code==1177) {
            // A read-only file is a permanent condition, not a sharing race.
            try{if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReadOnly)!=0)return false;}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return code==5||code==32||code==33||code==1175||code==1176||code==1177;
    }
    internal static void Retry(Action action,string path,string operation,Action<string> log) {
        for(int attempt=0;;attempt++) {
            try {
                action();
                if(attempt>0)Report(log,"FILE_RETRY_SUCCEEDED operation="+operation+" attempts="+(attempt+1)+" path="+path);
                return;
            }
            catch(Exception error) {
                if(!Transient(error,path))throw;
                var code=error.HResult&0xffff;
                if(attempt==Delays.Length) {
                    Report(log,"FILE_RETRY_EXHAUSTED operation="+operation+" attempts="+(attempt+1)+" win32="+code+" path="+path);
                    throw new IOException("文件暂时无法更新，自动重试后仍被占用或拒绝访问："+path+"。请关闭占用文件的程序后重试。",error);
                }
                Report(log,"FILE_RETRY operation="+operation+" attempt="+(attempt+1)+"/"+(Delays.Length+1)+" win32="+code+" delayMs="+Delays[attempt]+" path="+path);
                Thread.Sleep(Delays[attempt]);
            }
        }
    }
    static string Hash(string path) {
        using(var input=File.OpenRead(path))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(input));
    }
    static bool Matches(string path,long length,string hash) {
        if(!File.Exists(path))return false;
        try{return new FileInfo(path).Length==length&&Hash(path)==hash;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }
    static void Publish(string temporary,string destination,Action<string> log) {
        var length=new FileInfo(temporary).Length;var hash=Hash(temporary);
        Retry(delegate {
            // Also recognizes a completed rename if Windows reported a partial
            // ReplaceFile failure. Repeating it must not destroy the new file.
            if(Matches(destination,length,hash))return;
            if(File.Exists(destination))File.Replace(temporary,destination,null);
            else File.Move(temporary,destination);
        },destination,"replace",log);
    }
    static void Cleanup(string temporary,Action<string> log) {
        try{if(File.Exists(temporary))File.Delete(temporary);}
        catch(IOException error){Report(log,"TEMP_CLEANUP_DEFERRED path="+temporary+" error="+error.Message);}
        catch(UnauthorizedAccessException error){Report(log,"TEMP_CLEANUP_DEFERRED path="+temporary+" error="+error.Message);}
    }
    internal static void Text(string destination,string text,Action<string> log) {
        var temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                var bytes=new System.Text.UTF8Encoding(false).GetBytes(text);output.Write(bytes,0,bytes.Length);output.Flush(true);
            }
            Publish(temporary,destination,log);
        }finally{Cleanup(temporary,log);}
    }
    internal static void Copy(string source,string destination,Action<string> log) {
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        var temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var input=File.OpenRead(source))using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){input.CopyTo(output);output.Flush(true);}
            Publish(temporary,destination,log);
        }finally{Cleanup(temporary,log);}
    }
    internal static void Delete(string path,Action<string> log) {
        Retry(delegate{File.Delete(path);},path,"delete",log);
    }
}
