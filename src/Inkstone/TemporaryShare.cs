using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Inkstone;

internal static class TemporaryShare
{
    private static readonly Regex Header = new(@"\A\[inkstone-share-v1\]: <urn:inkstone:([0-9]{10}|never):([0-9]{1,6})>\r?\n\r?\n");
    private const string HostPattern = @"https://i\.ibb\.co/[a-zA-Z0-9_-]+/[a-zA-Z0-9._~-]+";
    private static readonly Regex Remote = new(@"(?<=\(<)(" + HostPattern + @")#inkstone-([A-F0-9]{64})(?=>\))");
    private static readonly UTF8Encoding Utf8 = new(false);
    internal static bool IsShare(string text) => Header.IsMatch(text);
    internal static DateTimeOffset? Expiry(string text)
    {
        var m = Header.Match(text);
        return m.Success && m.Groups[1].Value != "never" ? DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[1].Value)) : null;
    }

    // Read-only compatibility with the linked Markdown copies generated in 1.0.11.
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
