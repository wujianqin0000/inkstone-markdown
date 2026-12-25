using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Inkstone;

public sealed record PreviewSummary(int Revision, Heading[] Headings, string[] Warnings);
public sealed record PreviewScroll(int Revision, double Line, string? Edge);
internal sealed record SourceRange(int Revision, int Start, int End);

public sealed class PreviewController(WebView2 view) : IDisposable
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private readonly ResourceResolver resources = new();
    internal EmbeddedScreenshots Screenshots { get; set; } = new();
    private readonly SemaphoreSlim renderLock = new(1);
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<int, TaskCompletionSource<PreviewSummary>> rendering = new();
    private int revision, previousRevision;
    private string? previousSource;
    // This serializer is only for structured WebView messages, never inline script.
    private static readonly JsonSerializerOptions Messages = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private string RenderMessage(int id, string source, string directory, bool export)
    {
        var prefix = 0;
        var tail = 0;
        var previous = previousSource;
        if (previous is not null && !export)
        {
            prefix = previous.AsSpan().CommonPrefixLength(source.AsSpan());
            if (prefix > 0 && char.IsHighSurrogate(source[prefix - 1])) prefix--;
            var limit = Math.Min(previous.Length, source.Length) - prefix;
            while (tail < limit && previous[^(tail + 1)] == source[^(tail + 1)]) tail++;
            if (tail > 0 && char.IsLowSurrogate(source[^tail])) tail--;
        }
        return JsonSerializer.Serialize(new {
            kind = "render", revision = id, baseDirectory = directory, export, prefix, tail,
            baseRevision = previousRevision, source = source[prefix..(source.Length - tail)]
        }, Messages);
    }
    public event Action<string>? LinkClicked;
    public event Action<PreviewScroll>? Scrolled;
    internal event Action<SourceRange>? SourceClicked;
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
                case "sourceClick": SourceClicked?.Invoke(m.Deserialize<SourceRange>(Json)!); break;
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
            var payload = await Task.Run(() => RenderMessage(id, source, directory, export));
            view.CoreWebView2.PostWebMessageAsJson(payload);
            var result = await completion.Task.WaitAsync(TimeSpan.FromSeconds(75));
            previousSource = source;
            previousRevision = id;
            return result;
        }
        catch
        {
            previousSource = null; // A cancelled or failed render may have a partially updated DOM.
            throw;
        }
        finally { rendering.Remove(id); }
    }
    public void InvalidateRender() { if (rendering.Count != 0) view.CoreWebView2?.PostWebMessageAsJson("{\"kind\":\"invalidate\"}"); }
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
            await view.ExecuteScriptAsync("window.ink.printing(true)");
            try
            {
                if (!await view.CoreWebView2.PrintToPdfAsync(temporary, settings)) throw new IOException("PDF 导出未完成，请重试。");
            }
            finally { await view.ExecuteScriptAsync("window.ink.printing(false)"); }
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
