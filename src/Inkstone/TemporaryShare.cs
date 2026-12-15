using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inkstone;

internal static class TemporaryShare
{
    internal const int Permanent = 0;
    private static readonly Regex Header = new(@"\A\[inkstone-share-v1\]: <urn:inkstone:([0-9]{10}|never):([0-9]{1,6})>\r?\n\r?\n");
    private static readonly Regex Token = new(@"(?<=\(<)inkstone-png-[a-f0-9]{32}\.png(?=>\))");
    private const string HostPattern = @"https://i\.ibb\.co/[a-zA-Z0-9_-]+/[a-zA-Z0-9._~-]+";
    private static readonly Regex Remote = new(@"(?<=\(<)(" + HostPattern + @")#inkstone-([A-F0-9]{64})(?=>\))");
    private static readonly Regex Direct = new(@"\A" + HostPattern + @"\z");
    private static readonly UTF8Encoding Utf8 = new(false);
    internal static bool IsShare(string text) => Header.IsMatch(text);
    internal static DateTimeOffset? Expiry(string text)
    {
        var m = Header.Match(text);
        return m.Success && m.Groups[1].Value != "never" ? DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[1].Value)) : null;
    }

    internal static Dictionary<string,string> Collect(string source, EmbeddedScreenshots images, string[] visible)
    {
        if (IsShare(source) || Remote.IsMatch(source))
            throw new IOException("请使用内嵌图片的本地原稿重新分享，或先转存为本地文档。");
        var result = new Dictionary<string,string>();
        var tokens = Token.Matches(source).Select(m => m.Value).ToHashSet();
        foreach (var key in visible.Distinct())
        {
            var data = images.Resolve(key);
            if (data != null && tokens.Contains(key)) result[key] = data;
            else if (!key.StartsWith("data:image/") && !(Uri.TryCreate(key, UriKind.Absolute, out var url) && url.Scheme is "https" or "http"))
                throw new IOException("含有本地附件或不支持的图片引用。请先将这些图片重新粘贴为内嵌截图。");
        }
        if (result.Count == 0) throw new IOException("没有可分享的内嵌截图。可直接发送普通文档。");
        return result;
    }

    internal static async Task<string> CreateAsync(HttpClient client, string key, int days, string source,
        Dictionary<string,string> images, Action<string> progress, CancellationToken ct)
    {
        if (days is not (7 or 15 or 30 or Permanent) || string.IsNullOrWhiteSpace(key) || images.Count == 0)
            throw new IOException("请检查有效期、截图和 ImgBB API 密钥。");
        var seconds = days * 86400;
        DateTimeOffset? until = days == Permanent ? null : DateTimeOffset.UtcNow.AddDays(days);
        const string endpoint = "https://api.imgbb.com/1/upload";
        var upload = days == Permanent ? endpoint : $"{endpoint}?expiration={seconds}";
        var links = new Dictionary<string,string>();
        var groups = images.GroupBy(p => p.Value).ToArray();
        int i = 0;
        foreach (var group in groups)
        {
            progress($"上传并校验截图 {++i} / {groups.Length}…");
            var png = Convert.FromBase64String(group.Key["data:image/png;base64,".Length..]);
            CheckPng(png);
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(key), "key");
            var file = new ByteArrayContent(png);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(file, "image", "screenshot.png");
            using var response = await client.PostAsync(upload, form, ct);
            if (!response.IsSuccessStatusCode) throw new IOException($"ImgBB 拒绝上传（{(int)response.StatusCode}），请检查密钥和服务状态。");
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var root = json.RootElement;
            var data = root.GetProperty("data");
            var url = data.GetProperty("url").GetString() ?? "";
            if (!root.GetProperty("success").GetBoolean() || !Direct.IsMatch(url) ||
                data.GetProperty("expiration").ToString() != seconds.ToString())
                throw new IOException("ImgBB 未确认有效期或图片直链，请检查图床账户。");
            var hash = Convert.ToHexString(SHA256.HashData(png));
            await DownloadAsync(client, url, hash, ct);
            foreach (var pair in group) links.Add(pair.Key, url + "#inkstone-" + hash);
        }
        int count = 0;
        var body = Token.Replace(source, m => {
            if (!links.TryGetValue(m.Value, out var link)) return m.Value;
            count++;
            return link;
        });
        if (count == 0 || until <= DateTimeOffset.UtcNow) throw new IOException("分享链接已失效，请重新生成。");
        var marker = until?.ToUnixTimeSeconds().ToString() ?? "never";
        return $"[inkstone-share-v1]: <urn:inkstone:{marker}:{count}>\n\n" + body;
    }

    internal static async Task<string> RestoreAsync(HttpClient client, string text, Action<string> progress, CancellationToken ct)
    {
        var header = Header.Match(text);
        if (!header.Success) throw new IOException("请先打开墨阅生成的分享版。");
        var body = text[header.Length..];
        var matches = Remote.Matches(body);
        if (matches.Count == 0 || matches.Count != int.Parse(header.Groups[2].Value))
            throw new IOException("分享图片引用不完整，请重新打开原分享版。");
        var images = new Dictionary<string,string>();
        long size = Utf8.GetByteCount(body);
        foreach (Match m in matches)
        {
            if (!images.TryGetValue(m.Value, out var data))
            {
                progress($"下载并校验截图 {images.Count + 1}…");
                data = EmbeddedScreenshots.ToDataUrl(await DownloadAsync(client, m.Groups[1].Value, m.Groups[2].Value, ct));
                images.Add(m.Value, data);
            }
            size += data.Length - m.Length;
            if (size > EmbeddedScreenshots.DocumentLimit) throw new IOException("转存后超过 32 MB，请向发送者索取原稿。");
        }
        return Remote.Replace(body, m => images[m.Value]);
    }

    private static async Task<byte[]> DownloadAsync(HttpClient client, string url, string hash, CancellationToken ct)
    {
        using var response = await client.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode) throw new IOException("图片已过期或暂时不可访问，请重试或向发送者索取原稿。");
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        CheckPng(bytes);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != hash) throw new IOException("图片与原稿不一致，已停止处理。");
        return bytes;
    }

    private static void CheckPng(byte[] bytes)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (bytes.Length > ClipboardImages.MaxBytes || !bytes.AsSpan().StartsWith(signature))
            throw new IOException("图片不是有效的 PNG 或超过 20 MB。");
    }

    internal static async Task SaveCopyAsync(string target, string text, CancellationToken ct)
    {
        if (Utf8.GetByteCount(text) > EmbeddedScreenshots.DocumentLimit) throw new IOException("副本超过 32 MB。");
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, text, Utf8, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, target, false);
        }
        finally { ClipboardImages.TryDelete(temp); }
    }
}
