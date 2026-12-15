using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Inkstone;

public sealed record PreviewSummary(int Revision, Heading[] Headings, string[] Warnings);
public sealed record PreviewScroll(int Revision, double Line, string? Edge);

public sealed class PreviewController(WebView2 view) : IDisposable
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private readonly ResourceResolver resources = new();
    internal EmbeddedScreenshots Screenshots { get; set; } = new();
    private readonly SemaphoreSlim renderLock = new(1);
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<int, TaskCompletionSource<PreviewSummary>> rendering = new();
    private int revision;
    public event Action<string>? LinkClicked;
    public event Action<PreviewScroll>? Scrolled;
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Paths.UserData);
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Paths.UserData, "WebView2"));
        await view.EnsureCoreWebView2Async(environment);
        view.CoreWebView2.SetVirtualHostNameToFolderMapping("inkstone.local", Paths.Web, CoreWebView2HostResourceAccessKind.DenyCors);
        view.CoreWebView2.Settings.IsStatusBarEnabled = false;
        view.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        view.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
        view.CoreWebView2.Settings.AreDevToolsEnabled = false;
        view.CoreWebView2.NavigationCompleted += (_, e) => { if (!e.IsSuccess) ready.TrySetException(new IOException("预览页面加载失败：" + e.WebErrorStatus)); };
        if (Environment.GetEnvironmentVariable("INKSTONE_DIAGNOSTICS") == "1")
        {
            view.CoreWebView2.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown").DevToolsProtocolEventReceived += (_, e) => File.AppendAllText(Path.Combine(Paths.UserData, "render-debug.log"), e.ParameterObjectAsJson + "\n");
            view.CoreWebView2.GetDevToolsProtocolEventReceiver("Log.entryAdded").DevToolsProtocolEventReceived += (_, e) => File.AppendAllText(Path.Combine(Paths.UserData, "render-debug.log"), e.ParameterObjectAsJson + "\n");
            await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
            await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Log.enable", "{}");
        }
        view.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
        view.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://inkstone.local/", StringComparison.Ordinal)) e.Cancel = true; };
        view.CoreWebView2.WebMessageReceived += OnMessage;
        view.Source = new Uri("https://inkstone.local/index.html");
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var json = JsonDocument.Parse(e.WebMessageAsJson); var m = json.RootElement;
            switch (m.GetProperty("kind").GetString())
            {
                case "ready": ready.TrySetResult(); break;
                case "rendered":
                    if (rendering.TryGetValue(m.GetProperty("revision").GetInt32(), out var complete))
                        complete.TrySetResult(JsonSerializer.Deserialize<PreviewSummary>(m.GetRawText(), Json)!);
                    break;
                case "renderSuperseded":
                    if (rendering.TryGetValue(m.GetProperty("revision").GetInt32(), out var superseded)) superseded.TrySetCanceled();
                    break;
                case "renderFailed":
                    if (rendering.TryGetValue(m.GetProperty("revision").GetInt32(), out var failed)) failed.TrySetException(new IOException(m.GetProperty("error").GetString()));
                    break;
                case "link": LinkClicked?.Invoke(m.GetProperty("href").GetString() ?? ""); break;
                case "previewScroll": Scrolled?.Invoke(JsonSerializer.Deserialize<PreviewScroll>(m.GetRawText(), Json)!); break;
                case "image":
                    var id = m.GetProperty("id").GetInt32(); string? data = null, error = null;
                    try
                    {
                        var src = m.GetProperty("src").GetString()!;
                        data = Screenshots.Resolve(src) ?? await resources.ReadImageAsync(src, m.GetProperty("baseDirectory").GetString()!);
                    }
                    catch (Exception ex) { error = ex.Message; }
                    if (view.CoreWebView2 is not null) view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "imageResult", id, data, error }, Json));
                    break;
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
    public async Task<RenderSnapshot> RenderAsync(string source, string directory)
    {
        await renderLock.WaitAsync();
        try
        {
            await RenderCoreAsync(source, directory, true);
            var result = await view.ExecuteScriptAsync("window.ink.snapshot()");
            return JsonSerializer.Deserialize<RenderSnapshot>(result, Json) ?? throw new IOException("预览结果为空。");
        }
        finally { renderLock.Release(); }
    }
    public async Task<PreviewSummary> RenderPreviewAsync(string source, string directory)
    {
        await renderLock.WaitAsync();
        try { return await RenderCoreAsync(source, directory, false); }
        finally { renderLock.Release(); }
    }
    private async Task<PreviewSummary> RenderCoreAsync(string source, string directory, bool export)
    {
        var id = ++revision;
        var completion = new TaskCompletionSource<PreviewSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
        rendering[id] = completion;
        try
        {
            // Serialize large documents without blocking the WPF input thread.
            var payload = await Task.Run(() => JsonSerializer.Serialize(new { revision = id, source, baseDirectory = directory, export }, Json));
            await view.ExecuteScriptAsync("window.ink.render(" + payload + "); void 0;");
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(75));
        }
        finally { rendering.Remove(id); }
    }
    public void InvalidateRender() => view.CoreWebView2?.PostWebMessageAsJson("{\"kind\":\"invalidate\"}");
    public void RequestScrollPosition() => view.CoreWebView2?.PostWebMessageAsJson("{\"kind\":\"requestScroll\"}");
    public void ClearScrollAnchor() => view.CoreWebView2?.PostWebMessageAsJson("{\"kind\":\"clearScrollAnchor\"}");
    public void SyncSourceScroll(int revision, double line, string? edge) => view.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "sourceScroll", revision, line, edge }, Json));
    public Task<string> DiagnosticsAsync() => view.ExecuteScriptAsync("window.ink.diagnostics()");
    public Task ScrollToAsync(string id) => view.ExecuteScriptAsync("window.ink.scrollTo(" + JsonSerializer.Serialize(id) + ")");
    public async Task<bool> FindAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var result = await view.ExecuteScriptAsync("window.find(" + JsonSerializer.Serialize(text) + ", false, false, true, false, false, false)");
        return result == "true";
    }
    public async Task SavePdfAsync(string destination, bool landscape)
    {
        var style = "@page{size:A4 " + (landscape ? "landscape" : "portrait") + ";margin:18mm 16mm}@media print{.diagram svg,img{max-height:" + (landscape ? "140mm" : "230mm") + ";object-fit:contain}}";
        await view.ExecuteScriptAsync("(()=>{let s=document.getElementById('print-settings');if(!s){s=document.createElement('style');s.id='print-settings';document.head.append(s)}s.textContent=" + JsonSerializer.Serialize(style) + "})()");
        var settings = view.CoreWebView2.Environment.CreatePrintSettings();
        settings.Orientation = landscape ? CoreWebView2PrintOrientation.Landscape : CoreWebView2PrintOrientation.Portrait;
        settings.ShouldPrintBackgrounds = true; settings.ShouldPrintHeaderAndFooter = false;
        settings.PageWidth = 8.2677165; settings.PageHeight = 11.6929134;
        settings.MarginTop = settings.MarginBottom = 18 / 25.4; settings.MarginLeft = settings.MarginRight = 16 / 25.4;
        var temporary = Path.GetFullPath(destination) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            if (!await view.CoreWebView2.PrintToPdfAsync(temporary, settings)) throw new IOException("PDF 导出未完成，请重试。");
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public async Task CaptureAsync(string path)
    {
        await using var stream = File.Create(path); await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
    }
    public void Dispose() { resources.Dispose(); view.Dispose(); }
}
