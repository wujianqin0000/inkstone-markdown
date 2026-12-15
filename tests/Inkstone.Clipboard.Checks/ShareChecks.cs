using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Inkstone;

internal sealed class ShareChecks(byte[] original) : HttpMessageHandler
{
    private int gets;
    private bool expired, corrupt;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        const string link = "https://i.ibb.co/ABC-123/screenshot.png";
        if (request.Method != HttpMethod.Get || request.RequestUri!.AbsoluteUri != link || request.Headers.Authorization != null)
            throw new Exception("Legacy attachments must be read anonymously");
        gets++;
        return Task.FromResult(expired ? new HttpResponseMessage(HttpStatusCode.NotFound) :
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(corrupt ? original[..^1] : original) });
    }

    internal static async Task RunAsync(MainWindow window, PreviewController preview, string source, string disk,
        string originalPath, string root, Action<bool,string> check)
    {
        var png = disk.Split("](<")[1].Split(">)")[0];
        var bytes = Convert.FromBase64String(png.Split(',')[1]);
        var mock = new ShareChecks(bytes);
        using var http = new HttpClient(mock);
        var body = disk.Replace(png, "https://i.ibb.co/ABC-123/screenshot.png#inkstone-" + Convert.ToHexString(SHA256.HashData(bytes)));
        string Legacy(string deadline) => $"[inkstone-share-v1]: <urn:inkstone:{deadline}:2>\n\n" + body;
        string shared = "";
        var permanent = Legacy("never");
        var saved = Path.Combine(root,"permanent.md");
        await TemporaryShare.SaveCopyAsync(saved,permanent,default);
        var reopened = (await DocumentFiles.ReadAsync(saved)).Text;
        check(TemporaryShare.IsShare(reopened) && TemporaryShare.Expiry(reopened)==null,
            "legacy permanent share reopens without a deadline");
        var local = await TemporaryShare.RestoreAsync(http,reopened,_=>{},default);
        check(local.Replace("\r\n","\n")==disk.Replace("\r\n","\n"),"permanent share restores original screenshots and Markdown");
        foreach (var days in new[] {7,15,30})
        {
            mock.gets = 0;
            shared = Legacy(DateTimeOffset.UtcNow.AddDays(days).ToUnixTimeSeconds().ToString());
            check(Math.Abs((TemporaryShare.Expiry(shared)!.Value-DateTimeOffset.UtcNow).TotalDays-days)<0.001,
                $"legacy {days} day deadline recognized");
            var restored = await TemporaryShare.RestoreAsync(http,shared,_=>{},default);
            check(mock.gets==1 && restored.Replace("\r\n","\n")==disk.Replace("\r\n","\n"),
                $"{days} days, identical offline Markdown restored");
        }
        async Task Reject(Func<Task> operation, string label)
        {
            try { await operation(); }
            catch (IOException) { check(true,label); return; }
            throw new Exception(label);
        }
        mock.expired = true;
        await Reject(()=>TemporaryShare.RestoreAsync(http,shared,_=>{},default),"expired download blocks incomplete offline copy");
        mock.expired=false;mock.corrupt=true;
        await Reject(()=>TemporaryShare.RestoreAsync(http,shared,_=>{},default),"corrupted legacy image blocks restore");
        mock.corrupt=false;
        await Reject(()=>TemporaryShare.RestoreAsync(http,shared.Replace("i.ibb.co","other.example"),_=>{},default),"changed image host refused");
        await Reject(()=>TemporaryShare.SaveCopyAsync(originalPath,shared,default),"cannot overwrite original");
        var target = Path.Combine(root,"shared.md");
        try { await TemporaryShare.SaveCopyAsync(target,shared,new CancellationToken(true)); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { check(!File.Exists(target),"cancelled copy leaves no output"); }
        await TemporaryShare.SaveCopyAsync(target,shared,default);
        check(File.ReadAllText(originalPath)==disk && File.ReadAllText(target)==shared,"copy saved separately without changing original");
        var update = typeof(MainWindow).GetMethod("UpdateShareBanner",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
        var text = typeof(MainWindow).GetField("editorText",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
        var banner = (TextBlock)window.FindName("ShareExpiry");
        text.SetValue(window,shared);update.Invoke(window,null);
        check(banner.Text.Contains("还剩"),"live countdown shown for a share");
        text.SetValue(window,reopened);update.Invoke(window,null);
        check(banner.Text.Contains("不自动删除") && !banner.Text.Contains("还剩") && ((Border)window.FindName("ShareBanner")).Visibility==Visibility.Visible,
            "permanent share keeps the local save action without a countdown");
        text.SetValue(window,shared.Replace(TemporaryShare.Expiry(shared)!.Value.ToUnixTimeSeconds().ToString(),"1000000000"));update.Invoke(window,null);
        check(banner.Text.Contains("到期"),"expired share warns the recipient");
        text.SetValue(window,source);update.Invoke(window,null);
        check(((Border)window.FindName("ShareBanner")).Visibility==Visibility.Collapsed,"local document hides sharing banner");
    }
}
