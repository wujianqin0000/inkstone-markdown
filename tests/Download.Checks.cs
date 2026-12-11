using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Threading;
using InkstoneSetup;

internal static class DownloadChecks {
    static int Main(string[] args) {
        var watch=Stopwatch.StartNew();int progress=-1,status=0;string message="",error="";
        var item=new ComponentFile{id="core",version="1.0.7",url=args[0],bytes=long.Parse(args[1]),sha256=args[2]};
        using(var cancel=new CancellationTokenSource()) {
            int delay=int.Parse(args[5]),scheduled=0;if(delay>0)cancel.CancelAfter(15000);
            try{OnDemandComponents.Download(item,args[3],delegate(int p,string s){progress=p;message=s;if(delay==-1&&s.StartsWith("正在校验"))cancel.Cancel();if(delay>0&&p>0&&s.StartsWith("正在下载")&&Interlocked.Exchange(ref scheduled,1)==0)cancel.CancelAfter(delay);},cancel.Token);}
            catch(OperationCanceledException){status=2;}
            catch(InvalidDataException ex){status=3;error=ex.Message;}
            catch(IOException ex){status=4;error=ex.ToString();}
            catch(Exception ex){status=1;error=ex.ToString();}
        }
        using(var output=File.Create(args[4]))new DataContractJsonSerializer(typeof(Result)).WriteObject(output,new Result{status=status,elapsedMs=watch.ElapsedMilliseconds,progress=progress,message=message,error=error});
        if(error.Length>0)Console.Error.WriteLine(error);return status;
    }
    [System.Runtime.Serialization.DataContract]internal sealed class Result {
        [System.Runtime.Serialization.DataMember]public int status,progress;
        [System.Runtime.Serialization.DataMember]public long elapsedMs;
        [System.Runtime.Serialization.DataMember]public string message,error;
    }
}
