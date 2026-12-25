using Inkstone;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

internal sealed class HtmlShareChecks : HttpMessageHandler
{
    private const string Address = "https://example-test.drophtml.run/";
    private int days = 7;
    private string url = Address, sent = "";
    private int posts;
    private bool compressed, wrongExpiry;
    private HttpStatusCode status = HttpStatusCode.OK;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if (request.Headers.Authorization != null || request.Headers.Contains("Cookie"))
            throw new Exception("Unexpected credentials");
        string expected = "https://drophtml.page/deploy?ttl="+days*86400;
        if (request.RequestUri!.AbsoluteUri!=expected || request.Method!=HttpMethod.Post) throw new Exception("Invalid endpoint");
        posts++;
        if (status!=HttpStatusCode.OK) return new(status);
        compressed=request.Content!.Headers.ContentType!.MediaType=="application/zip";
        if (compressed)
        {
            using var zip = new ZipArchive(await request.Content.ReadAsStreamAsync(ct));
            using var reader = new StreamReader(zip.GetEntry("index.html")!.Open());
            sent = await reader.ReadToEndAsync(ct);
        }
        else sent=await request.Content.ReadAsStringAsync(ct);
        DateTimeOffset? expiry=DateTimeOffset.UtcNow.AddDays(wrongExpiry ? 1 : days);
        return Reply(new {url,expires_at=expiry,claim_token="private-token"});
    }

    private static HttpResponseMessage Reply(object body)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body))};

    internal static async Task RunAsync(PreviewController preview,string source,string folder,Action<bool,string> check)
    {
        var exporter = new ExportService();
        var mock = new HtmlShareChecks();
        using var client = new HttpClient(mock);
        var plain=HtmlShare.Build(exporter,await preview.RenderAsync("# 未保存的文字\n\n没有截图。",folder));
        var anonymous=await HtmlShare.PublishAsync(client,plain,7,default);
        check(anonymous.Url==Address && anonymous.LifetimeMatches && mock.sent.Contains("没有截图") && !mock.sent.Contains(folder),
            "anonymous HTML link for unsaved text without images or file paths");
        var example = source + "\n\n$E=mc^2$\n\n" + new string('~',3) + "mermaid\nflowchart TD\n A-->B\n" + new string('~',3);
        var snapshot=await preview.RenderAsync(example,folder);
        var html=HtmlShare.Build(exporter,snapshot);
        check(html.Contains("data:image/png;base64,") && html.Contains("katex-mathml") && html.Contains("<svg") && !html.Contains("inkstone-png-") && html.Contains("noindex"),
            "real WebView export includes screenshots, equations, diagrams and no editor markers");
        try { HtmlShare.Build(exporter,snapshot with {Warnings=["missing image"]});throw new Exception("Warnings ignored"); }
        catch(IOException){check(true,"incomplete pages are blocked before publishing");}
        async Task Reject(Func<Task> action,string message)
        {
            try{await action();throw new Exception(message);}catch(IOException){check(true,message);}
        }
        foreach (int unsupported in new[]{0,15,30})
        {
            try { await HtmlShare.PublishAsync(client,html,unsupported,default); throw new Exception("Unsupported duration accepted"); }
            catch(ArgumentOutOfRangeException) { check(mock.posts==1,$"unsupported period {unsupported} blocked before upload"); }
        }
        foreach(var days in new[]{1,3,7})
        {
            mock.days=days;
            var page=await HtmlShare.PublishAsync(client,html,days,default);
            check(mock.sent==html && page.LifetimeMatches && page.ExpiresAt.HasValue,$"anonymous {days} day HTML share");
        }
        mock.days=7;
        var samples = Path.Combine(AppContext.BaseDirectory, "Samples");
        var linkedSource = "| 任务 | 图片 |\n|---|---|\n| 452942 | [切换前](images/测试图片.png) / [切换后](images/测试图片.png) |";
        var linked = await preview.RenderAsync(linkedSource, samples);
        var linkedPage = HtmlShare.Build(exporter, linked);
        await HtmlShare.PublishAsync(client, linkedPage, 7, default);
        check(mock.sent.Split("data:image/png;base64,").Length == 3 && mock.sent.Contains("切换前") &&
            mock.sent.Contains("切换后") && !mock.sent.Contains("images/") && !mock.sent.Contains(samples),
            "shared HTML includes both local images and labels without the original paths");
        var doc = await exporter.SaveWordAsync(Path.Combine(Path.GetDirectoryName(folder)!, "linked.docx"), linkedSource, linked);
        using (var zip = ZipFile.OpenRead(doc.Path))
        using (var stream = zip.GetEntry("word/document.xml")!.Open())
        {
            var xml = System.Xml.Linq.XDocument.Load(stream);
            System.Xml.Linq.XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            check(doc.Warnings.Length == 0 && xml.Descendants(w+"tc").Any(cell =>
                cell.Descendants(w+"drawing").Count() == 2 && cell.Value.Contains("切换前") && cell.Value.Contains("切换后"))
                && zip.Entries.Any(entry => entry.FullName.StartsWith("word/media/")),
                "Word table embeds two pictures beside editable link labels");
        }
        var big=new string('x',10_000_001);
        await HtmlShare.PublishAsync(client,big,7,default);
        check(mock.compressed && mock.sent==big,"large pages are sent as an index.html ZIP");
        mock.wrongExpiry=true;
        check(!(await HtmlShare.PublishAsync(client,plain,7,default)).LifetimeMatches,"unexpected lifetime is flagged");
        mock.url="https://example.drophtml.run.other.invalid/";
        await Reject(()=>HtmlShare.PublishAsync(client,html,7,default),"untrusted link blocked");
        mock.status=HttpStatusCode.PaymentRequired;
        await Reject(()=>HtmlShare.PublishAsync(client,html,7,default),"payment response stops the share without checkout");
        mock.status=HttpStatusCode.TooManyRequests;
        await Reject(()=>HtmlShare.PublishAsync(client,html,7,default),"rate limiting reported without publishing twice");
        var sentBefore=mock.posts;
        try{await HtmlShare.PublishAsync(client,html,7,new CancellationToken(true));throw new Exception("Ignored cancellation");}
        catch(OperationCanceledException){check(mock.posts==sentBefore,"cancel before upload sends no request");}
        string copied="";
        int clicks=0;
        var dialog=new HtmlShareWindow((d,_,_)=>{
            if(d!=7)throw new Exception("Anonymous credentials leak");
            clicks++;return Task.FromResult(anonymous);
        },value=>copied=value);
        check(dialog.Duration.Items.Count==3 && dialog.FindName("KeyBox")==null,"only anonymous sharing options offered");
        void Click()=>dialog.Generate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click();
        check(copied==Address && dialog.Link.Text==Address && dialog.OpenPage.Visibility==Visibility.Visible,"share button copies only the public URL");
        Click();check(clicks==1,"copy again does not republish the page");dialog.Close();
        await preview.RenderAsync(source,folder);
    }
}
