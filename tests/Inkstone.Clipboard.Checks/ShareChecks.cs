using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Inkstone;
using Microsoft.Web.WebView2.Wpf;

internal sealed class ShareChecks(byte[] original) : HttpMessageHandler
{
    private int days, posts, gets;
    private bool expired, corrupt, ignoreExpiration;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        const string link = "https://i.ibb.co/ABC-123/screenshot.png";
        if (request.Method == HttpMethod.Post)
        {
            posts++;
            int seconds = days * 86400;
            var fields = ((MultipartFormDataContent)request.Content!).ToArray();
            var expected = days == 0 ? "https://api.imgbb.com/1/upload" : $"https://api.imgbb.com/1/upload?expiration={seconds}";
            if (request.RequestUri!.AbsoluteUri != expected ||
                fields.Length != 2 || await fields[0].ReadAsStringAsync(ct) != "fake-key" ||
                !(await fields[1].ReadAsByteArrayAsync(ct)).SequenceEqual(original)) throw new Exception("Unexpected upload");
            var data = new { url = link, expiration = ignoreExpiration ? (days == 0 ? "604800" : "0") : seconds.ToString() };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { success=true, data })) };
        }
        if (request.RequestUri!.AbsoluteUri != link) throw new Exception("Unexpected download");
        gets++;
        if (expired) return new(HttpStatusCode.NotFound);
        return new(HttpStatusCode.OK) { Content = new ByteArrayContent(corrupt ? original[..^1] : original) };
    }

    internal static async Task RunAsync(MainWindow window, PreviewController preview, string source, string disk,
        string originalPath, string root, Action<bool,string> check)
    {
        var browser = (WebView2)window.FindName("Preview");
        var visible = JsonSerializer.Deserialize<string[]>(await browser.ExecuteScriptAsync("window.ink.shareSources()"))!;
        var images = TemporaryShare.Collect(source, preview.Screenshots, visible);
        check(images.Count == 2, "WebView identifies both visible embedded screenshots");
        var options = new ShareWindow(1,"fake-key");
        check(options.Days == 7 && options.ApiKey == "fake-key", "share dialog defaults to seven days");
        options.Lifetime.SelectedIndex=3;
        check(options.Days == 0,"permanent option disables automatic deletion");
        options.Close();
        var mock = new ShareChecks(Convert.FromBase64String(images.First().Value.Split(',')[1]));
        using var http = new HttpClient(mock);
        string shared = "";
        var permanent = await TemporaryShare.CreateAsync(http,"fake-key",options.Days,source,images,_=>{},default);
        var saved = Path.Combine(root,"permanent.md");
        await TemporaryShare.SaveCopyAsync(saved,permanent,default);
        var reopened = (await DocumentFiles.ReadAsync(saved)).Text;
        check(mock.posts==1 && mock.gets==1 && TemporaryShare.IsShare(reopened) && TemporaryShare.Expiry(reopened)==null,
            "permanent upload omits expiration and reopens without a deadline");
        var local = await TemporaryShare.RestoreAsync(http,reopened,_=>{},default);
        check(local.Replace("\r\n","\n")==disk.Replace("\r\n","\n"),"permanent share restores original screenshots and Markdown");
        foreach (var days in new[] {7,15,30})
        {
            mock.days = days;
            mock.posts = mock.gets = 0;
            shared = await TemporaryShare.CreateAsync(http,"fake-key", days,source,images,_=>{},default);
            check(mock.posts==1 && mock.gets==1 && shared.Split("https://i.ibb.co/").Length==3 &&
                !shared.Contains("base64") && !shared.Contains("inkstone-png-") && !shared.Contains("fake-key") &&
                Math.Abs((TemporaryShare.Expiry(shared)!.Value-DateTimeOffset.UtcNow).TotalDays-days)<0.001,
                $"{days} days, deduplicated upload, verified links and no secret");
            var restored = await TemporaryShare.RestoreAsync(http,shared,_=>{},default);
            check(mock.gets==2 && restored.Replace("\r\n","\n")==disk.Replace("\r\n","\n"),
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
        await Reject(()=>TemporaryShare.CreateAsync(http,"fake-key",30,source,images,_=>{},default),"corrupted remote image blocks sharing");
        mock.corrupt=false;mock.ignoreExpiration=true;
        await Reject(()=>TemporaryShare.CreateAsync(http,"fake-key",30,source,images,_=>{},default),"unconfirmed expiration blocks sharing");
        mock.days=0;
        await Reject(()=>TemporaryShare.CreateAsync(http,"fake-key",0,source,images,_=>{},default),"timed response blocks permanent sharing");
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
