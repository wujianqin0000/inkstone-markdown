using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inkstone;

internal sealed record SharedPage(string Url, DateTimeOffset? ExpiresAt, bool LifetimeMatches);

internal static class HtmlShare
{
    private const string Origin = "https://drophtml.page";
    private const int HtmlLimit = 10_000_000;
    private const int ArchiveLimit = 25_000_000;

    internal static string Build(ExportService exporter, RenderSnapshot snapshot)
    {
        if (snapshot.Warnings.Length > 0)
            throw new IOException("文档含有预览提示，请先在“帮助 → 查看当前文档提示”中检查并修复，再生成链接。");
        // Don't use the source filename or send the Markdown, image paths or editor state.
        return exporter.Html(snapshot, "墨阅 · 分享文档")
            .Replace("<head>", "<head><meta name=\"robots\" content=\"noindex,nofollow,noarchive\"><meta name=\"referrer\" content=\"no-referrer\">", StringComparison.Ordinal)
            .Replace("</style></head>", "@media screen and (max-width:600px){.markdown-body{padding:18px 16px 36px}h1{font-size:1.75em}pre{max-width:100%}}</style></head>", StringComparison.Ordinal);
    }

    private static async Task<HttpContent> PrepareAsync(string html, CancellationToken ct)
    {
        var size = Encoding.UTF8.GetByteCount(html);
        if (size <= HtmlLimit) return new StringContent(html, Encoding.UTF8, "text/html");
        if (size > 100_000_000) throw new IOException("网页超过 100 MB，请缩小图片或拆分文档。");
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            await using var entry = zip.CreateEntry("index.html", CompressionLevel.Fastest).Open();
            await using var writer = new StreamWriter(entry, new UTF8Encoding(false));
            await writer.WriteAsync(html.AsMemory(), ct);
        }
        if (buffer.Length > ArchiveLimit) throw new IOException("网页压缩后仍超过 25 MB，请缩小图片或拆分文档。");
        return new ByteArrayContent(buffer.ToArray()) { Headers = { ContentType = new MediaTypeHeaderValue("application/zip") } };
    }

    private static async Task<JsonDocument> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new IOException((int)response.StatusCode switch
            {
                401 or 402 or 403 => "免费分享服务暂不可用，请稍后重试或导出 HTML 文件分享。",
                413 => "网页超过托管服务的大小限制，请缩小图片后重试。",
                429 => "分享次数过多，请稍后再试。",
                _ => $"网页服务暂时无法完成请求（HTTP {(int)response.StatusCode}）。"
            });
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
    }

    internal static async Task<SharedPage> PublishAsync(HttpClient client, string html, int days, CancellationToken ct)
    {
        if (days is not (1 or 3 or 7)) throw new ArgumentOutOfRangeException(nameof(days));
        ct.ThrowIfCancellationRequested();
        var endpoint = Origin + "/deploy?ttl=" + days * 86400;
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Content = await PrepareAsync(html, ct);
        ct.ThrowIfCancellationRequested();
        var start = DateTimeOffset.UtcNow;
        using var result = await SendAsync(client, request, ct);
        var json = result.RootElement;
        var url = json.GetProperty("url").GetString() ?? "";
        if (!Regex.IsMatch(url, @"\Ahttps://[a-z0-9][a-z0-9-]{0,62}\.drophtml\.run/?\z"))
            throw new IOException("网页服务返回的链接不可信，未复制。");
        var expiry = json.GetProperty("expires_at");
        DateTimeOffset? until = expiry.ValueKind == JsonValueKind.Null ? null : expiry.GetDateTimeOffset();
        var matches = until.HasValue && Math.Abs((until.Value - start.AddDays(days)).TotalMinutes) < 5;
        return new SharedPage(url, until, matches);
    }
}
