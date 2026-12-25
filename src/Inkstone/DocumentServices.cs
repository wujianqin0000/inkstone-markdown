using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Inkstone;

public sealed record Heading(string Id, string Text, int Level, int Line);
public sealed record ImageAsset(string Src, string Data, string? WordData, bool Linked = false);
public sealed record DiagramAsset(string Source, string? Png);
public sealed record RenderSnapshot(int Revision, string Html, Heading[] Headings, ImageAsset[] Images, DiagramAsset[] Diagrams, string[] Warnings);
public sealed record ExportResult(string Path, string[] Warnings);

public sealed class ResourceResolver : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(15) };
    private readonly Dictionary<string, (DateTime Time, string Data)> cache = new();
    private const int MaxBytes = 20 * 1024 * 1024;
    public async Task<string> ReadImageAsync(string src, string directory)
    {
        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Regex.IsMatch(src, @"^data:image/(png|jpeg|gif|webp|bmp|svg\+xml);base64,", RegexOptions.IgnoreCase) || src.Length > MaxBytes * 1.4)
                throw new IOException("图片数据格式不支持或超过 20 MB");
            return src;
        }
        var remote = Uri.TryCreate(src, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http");
        string key, mime; byte[] bytes;
        if (remote)
        {
            key = src;
            if (cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.Time < TimeSpan.FromMinutes(5)) return hit.Data;
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxBytes) throw new IOException("图片超过 20 MB：" + src);
            mime = response.Content.Headers.ContentType?.MediaType ?? Mime(Path.GetExtension(uri!.AbsolutePath));
            if (!IsImageMime(mime)) throw new IOException("链接返回的不是受支持图片：" + src);
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var buffer = new MemoryStream(); var chunk = new byte[81920]; int n;
            while ((n = await stream.ReadAsync(chunk)) > 0) { if (buffer.Length + n > MaxBytes) throw new IOException("图片超过 20 MB：" + src); buffer.Write(chunk, 0, n); }
            bytes = buffer.ToArray();
        }
        else
        {
            if (uri is not null && uri.IsAbsoluteUri && !uri.IsFile) throw new IOException("不支持的图片地址：" + src);
            var clean = Uri.UnescapeDataString(src.Split('#')[0]);
            var path = uri?.IsFile == true ? uri.LocalPath : Path.GetFullPath(clean, directory);
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("图片不存在：" + src);
            if (info.Length > MaxBytes) throw new IOException("图片超过 20 MB：" + src);
            key = path + "|" + info.LastWriteTimeUtc.Ticks;
            if (cache.TryGetValue(key, out var hit)) return hit.Data;
            mime = Mime(info.Extension); bytes = await File.ReadAllBytesAsync(path);
        }
        var data = "data:" + mime + ";base64," + Convert.ToBase64String(bytes);
        if (cache.Count > 64) cache.Clear(); cache[key] = (DateTime.UtcNow, data); return data;
    }
    public static string Mime(string extension) => extension.ToLowerInvariant() switch {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".svg" => "image/svg+xml", ".bmp" => "image/bmp", _ => throw new IOException("不支持的图片格式：" + extension)
    };
    private static bool IsImageMime(string s) => s is "image/png" or "image/jpeg" or "image/gif" or "image/webp" or "image/svg+xml" or "image/bmp";
    public void Dispose() => http.Dispose();
}

public static class DocumentFiles
{
    public static async Task<(string Text, Encoding Encoding)> ReadAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        // Strict decoding prevents silently replacing characters when saving legacy files.
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
        try { var text = await reader.ReadToEndAsync(); return (text, reader.CurrentEncoding); }
        catch (DecoderFallbackException) {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var encoding = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return (encoding.GetString(bytes), encoding);
        }
    }
    public static async Task WriteAtomicAsync(string path, string text, Encoding encoding)
    {
        var target = Path.GetFullPath(path); var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllTextAsync(temp, text, encoding); File.Move(temp, target, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed class ExportService
{
    private const string Reader = "markdown+tex_math_dollars+tex_math_single_backslash+pipe_tables+strikeout+task_lists-raw_html-raw_tex";
    private readonly string css = File.ReadAllText(Path.Combine(Paths.Web, "article.css"));
    public string Html(RenderSnapshot snapshot, string title, bool landscape = false)
    {
        var direction = landscape ? "@page{size:A4 landscape}" : "@page{size:A4 portrait}";
        return "<!doctype html>\n<html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src data:; img-src data:;\"><title>" + WebUtility.HtmlEncode(title) + "</title><style>" + css + direction + "</style></head><body><article class=\"markdown-body\">" + snapshot.Html + "</article></body></html>";
    }
    public Task SaveHtmlAsync(string path, RenderSnapshot snapshot, string title) => DocumentFiles.WriteAtomicAsync(path, Html(snapshot, title), new UTF8Encoding(false));

    public async Task<ExportResult> SaveWordAsync(string path, string source, RenderSnapshot snapshot, IProgress<string>? preparation = null)
    {
        if (InkstoneSetup.OnDemandComponents.Enabled(AppContext.BaseDirectory))
        {
            await Task.Run(() => InkstoneSetup.OnDemandComponents.EnsurePandoc(AppContext.BaseDirectory, (_, message) => preparation?.Report(message), CancellationToken.None));
            preparation?.Report("正在生成可编辑的 Word 文件，请稍候…");
        }
        if (!File.Exists(Paths.Pandoc)) throw new FileNotFoundException("缺少本地 Word 转换组件，请重新安装墨阅。", Paths.Pandoc);
        var temp = Path.Combine(Paths.UserData, "Export", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
        var warnings = new List<string>(snapshot.Warnings);
        try
        {
            var parsed = await PandocAsync(["--from=" + Reader, "--to=json"], source);
            AddWarnings(warnings, parsed.Error);
            var root = JsonNode.Parse(parsed.Output)!;
            var imageFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            var linkedFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            int imageIndex = 0;
            foreach (var image in snapshot.Images)
            {
                var data = image.WordData ?? image.Data;
                var mime = data[..data.IndexOf(';')];
                var ext = mime switch { "data:image/svg+xml" => ".svg", "data:image/jpeg" => ".jpg", "data:image/gif" => ".gif", "data:image/webp" => ".webp", "data:image/bmp" => ".bmp", _ => ".png" };
                var file = Path.Combine(temp, "image-" + imageIndex++ + ext);
                await File.WriteAllBytesAsync(file, Convert.FromBase64String(data[(data.IndexOf(',') + 1)..]));
                var files = image.Linked ? linkedFiles : imageFiles;
                files[image.Src] = file; files[Uri.UnescapeDataString(image.Src)] = file;
            }
            int chartIndex = 0, mathCount = 0;
            void Walk(JsonNode? node, string pictureWidth = "4.5in")
            {
                if (node is JsonObject obj)
                {
                    var type = (string?)obj["t"];
                    // Pandoc table column specifications are the third element of Table.c.
                    if (type == "Table" && obj["c"]?[2] is JsonArray columns && columns.Count > 0)
                        pictureWidth = FormattableString.Invariant($"{Math.Min(2.8, 6.0 / columns.Count):0.##}in");
                    if (type == "Link" && obj["c"] is JsonArray link && link[1] is JsonArray label &&
                        link[2]?[0] is JsonValue href && !label.Any(n => (string?)n?["t"] == "Image"))
                    {
                        var url = href.GetValue<string>();
                        if (linkedFiles.TryGetValue(url, out var path) || linkedFiles.TryGetValue(Uri.UnescapeDataString(url), out path))
                        {
                            // Retain formatted, editable labels and use a real inline drawing in the same cell.
                            var content = label.DeepClone().AsArray();
                            if (content.Count > 0) content.Add(new JsonObject { ["t"] = "LineBreak" });
                            var attributes = new JsonArray("", new JsonArray(), new JsonArray(new JsonArray("width", pictureWidth)));
                            content.Add(new JsonObject { ["t"] = "Image", ["c"] = new JsonArray(attributes, new JsonArray(), new JsonArray(path, "")) });
                            obj["t"] = "Span";
                            obj["c"] = new JsonArray(new JsonArray("", new JsonArray(), new JsonArray()), content);
                            return;
                        }
                    }
                    if (type == "Math") mathCount++;
                    if (type == "CodeBlock" && obj["c"] is JsonArray code && code[0]?[1] is JsonArray classes && classes.Any(n => (string?)n == "mermaid"))
                    {
                        var diagram = snapshot.Diagrams.ElementAtOrDefault(chartIndex++);
                        if (diagram?.Png is null) { warnings.Add("有流程图未能转换为 Word 图片。"); return; }
                        var file = Path.Combine(temp, "diagram-" + chartIndex + ".png");
                        File.WriteAllBytes(file, Convert.FromBase64String(diagram.Png[(diagram.Png.IndexOf(',') + 1)..]));
                        obj["t"] = "Para";
                        obj["c"] = new JsonArray(new JsonObject { ["t"] = "Image", ["c"] = new JsonArray(new JsonArray("", new JsonArray(), new JsonArray()), new JsonArray(new JsonObject { ["t"] = "Str", ["c"] = "流程图" }), new JsonArray(file, "")) });
                        return;
                    }
                    if (type == "Image" && obj["c"] is JsonArray img && img[2] is JsonArray target)
                    {
                        var src = (string?)target[0] ?? "";
                        if (imageFiles.TryGetValue(src, out var file) || imageFiles.TryGetValue(Uri.UnescapeDataString(src), out file)) target[0] = file;
                        else {
                            warnings.Add("Word 图片缺失：" + src);
                            obj["t"] = "Str"; obj["c"] = "[图片缺失：" + src + "]"; return;
                        }
                    }
                    foreach (var child in obj.ToArray()) Walk(child.Value, pictureWidth);
                }
                else if (node is JsonArray arr) foreach (var child in arr) Walk(child, pictureWidth);
            }
            Walk(root);
            var temporaryOutput = Path.Combine(temp, "output.docx");
            var converted = await PandocAsync(["--from=json", "--to=docx", "--standalone", "--output=" + temporaryOutput], root.ToJsonString());
            AddWarnings(warnings, converted.Error);
            StyleDocx(temporaryOutput, mathCount, warnings);
            var destinationTemp = Path.GetFullPath(path) + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.Copy(temporaryOutput, destinationTemp); File.Move(destinationTemp, path, true); }
            finally { if (File.Exists(destinationTemp)) File.Delete(destinationTemp); }
            return new(path, warnings.Distinct().ToArray());
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
    private static void AddWarnings(List<string> warnings, string stderr)
    {
        if (!string.IsNullOrWhiteSpace(stderr)) warnings.Add("Word 转换提示：" + stderr.Trim());
    }
    private static void StyleDocx(string path, int expectedMath, List<string> warnings)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XNamespace m = "http://schemas.openxmlformats.org/officeDocument/2006/math";
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        var stylesEntry = zip.GetEntry("word/styles.xml")!; XDocument styles;
        using (var stream = stylesEntry.Open()) styles = XDocument.Load(stream);
        foreach (var fonts in styles.Descendants(w + "rFonts")) { fonts.SetAttributeValue(w + "eastAsia", "微软雅黑"); }
        var normal = styles.Descendants(w + "style").FirstOrDefault(n => (string?)n.Attribute(w + "styleId") == "Normal");
        if (normal is not null)
        {
            var run = normal.Element(w + "rPr"); if (run is null) { run = new(w + "rPr"); normal.Add(run); }
            run.Element(w + "rFonts")?.Remove(); run.Add(new XElement(w + "rFonts", new XAttribute(w + "ascii", "Calibri"), new XAttribute(w + "hAnsi", "Calibri"), new XAttribute(w + "eastAsia", "微软雅黑")));
            var para = normal.Element(w + "pPr"); if (para is null) { para = new(w + "pPr"); normal.AddFirst(para); }
            para.Element(w + "spacing")?.Remove(); para.Add(new XElement(w + "spacing", new XAttribute(w + "after", "160"), new XAttribute(w + "line", "300"), new XAttribute(w + "lineRule", "auto")));
        }
        stylesEntry.Delete(); using (var stream = zip.CreateEntry("word/styles.xml").Open()) styles.Save(stream);
        var docEntry = zip.GetEntry("word/document.xml")!; XDocument doc;
        using (var stream = docEntry.Open()) doc = XDocument.Load(stream);
        if (doc.Descendants(m + "oMath").Count() < expectedMath) warnings.Add("部分公式未生成可编辑的 Word 数学对象，请检查输出。");
        var section = doc.Descendants(w + "sectPr").LastOrDefault();
        if (section is not null) {
            section.Element(w + "pgSz")?.Remove(); section.AddFirst(new XElement(w + "pgSz", new XAttribute(w + "w", "11906"), new XAttribute(w + "h", "16838")));
            section.Element(w + "pgMar")?.Remove(); section.Add(new XElement(w + "pgMar", new XAttribute(w + "top", "1021"), new XAttribute(w + "bottom", "1021"), new XAttribute(w + "left", "907"), new XAttribute(w + "right", "907"), new XAttribute(w + "header", "567"), new XAttribute(w + "footer", "567"), new XAttribute(w + "gutter", "0")));
        }
        foreach (var cell in doc.Descendants(w + "tc")) {
            foreach (var p in cell.Elements(w + "p")) { var props = p.Element(w + "pPr"); if (props is null) { props = new(w + "pPr"); p.AddFirst(props); } props.Add(new XElement(w + "wordWrap", new XAttribute(w + "val", "1"))); props.Element(w + "spacing")?.Remove(); props.Add(new XElement(w + "spacing", new XAttribute(w + "after", "60"), new XAttribute(w + "line", "240"), new XAttribute(w + "lineRule", "auto"))); }
        }
        foreach (var table in doc.Descendants(w + "tbl")) {
            var rows = table.Elements(w + "tr").ToArray();
            for (var i = 0; i < rows.Length; i++) {
                var props = rows[i].Element(w + "trPr"); if (props is null) { props = new(w + "trPr"); rows[i].AddFirst(props); }
                if (props.Element(w + "cantSplit") is null) props.Add(new XElement(w + "cantSplit"));
                if (i == 0) { if (props.Element(w + "tblHeader") is null) props.Add(new XElement(w + "tblHeader")); foreach (var p in rows[i].Descendants(w + "p")) { var pp = p.Element(w + "pPr")!; if (pp.Element(w + "keepNext") is null) pp.Add(new XElement(w + "keepNext")); } }
            }
        }
        docEntry.Delete(); using (var stream = zip.CreateEntry("word/document.xml").Open()) doc.Save(stream);
    }
    private static async Task<(string Output, string Error)> PandocAsync(string[] args, string input)
    {
        var start = new ProcessStartInfo(Paths.Pandoc) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("无法启动 Word 转换组件。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        try { await process.StandardInput.WriteAsync(input); process.StandardInput.Close(); await process.WaitForExitAsync(timeout.Token); }
        catch { try { process.Kill(true); } catch { } throw; }
        var stdout = await output; var stderr = await error;
        if (process.ExitCode != 0) throw new IOException("Word 转换失败：" + stderr);
        return (stdout, stderr);
    }
}
