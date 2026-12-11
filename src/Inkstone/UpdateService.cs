using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inkstone;

public sealed record IncrementalPackage(string FromVersion, string DownloadUrl, string Sha256, string RuntimeFingerprint, long Bytes);
public sealed record UpdateManifest(string Version, string DownloadUrl, string Sha256, string? Notes, IncrementalPackage[]? Incremental = null);
public sealed partial class UpdateService : IDisposable
{
    public const string DefaultSource = "https://github.com/wujianqin0000/inkstone-markdown/releases/latest/download/update.json";
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(15) };
    public static Version CurrentVersion => typeof(App).Assembly.GetName().Version ?? new(1, 0, 0);
    private static string SettingsPath => Path.Combine(Paths.UserData, "settings.json");
    public static string ReadSource()
    {
        if (!File.Exists(SettingsPath)) return DefaultSource;
        try { using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath)); return doc.RootElement.TryGetProperty("updateSource", out var source) ? source.GetString() ?? "" : DefaultSource; } catch { return DefaultSource; }
    }
    public static async Task SaveSourceAsync(string source)
    {
        if (!string.IsNullOrWhiteSpace(source)) ValidateUrl(source);
        Directory.CreateDirectory(Paths.UserData);
        var settings = File.Exists(SettingsPath) ? System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(SettingsPath)) as System.Text.Json.Nodes.JsonObject : null;
        settings ??= new(); settings["updateSource"] = source.Trim();
        await DocumentFiles.WriteAtomicAsync(SettingsPath, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new System.Text.UTF8Encoding(false));
    }
    private static Uri ValidateUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 || (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)))
            throw new IOException("更新地址须为 HTTPS 链接（本机测试可使用 HTTP）。");
        return uri;
    }
    public async Task<UpdateManifest> CheckAsync(string source, CancellationToken cancellation = default)
    {
        var uri = ValidateUrl(source); using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation); timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token); response.EnsureSuccessStatusCode();
        ValidateUrl(response.RequestMessage!.RequestUri!.AbsoluteUri);
        if (response.Content.Headers.ContentLength > 131072) throw new IOException("更新清单过大。");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var data = new MemoryStream(); var buffer = new byte[8192]; int n;
        while ((n = await stream.ReadAsync(buffer, timeout.Token)) > 0) { if (data.Length + n > 131072) throw new IOException("更新清单过大。"); await data.WriteAsync(buffer.AsMemory(0, n), timeout.Token); }
        var manifest = JsonSerializer.Deserialize<UpdateManifest>(data.ToArray(), PreviewController.Json) ?? throw new IOException("更新清单为空。");
        if (!Version.TryParse(manifest.Version, out var version) || version.Major < 1 || version.Build < 0) throw new IOException("更新版本号必须为 major.minor.patch 格式。");
        ValidateUrl(manifest.DownloadUrl ?? "");
        if (!Regex.IsMatch(manifest.Sha256 ?? "", "^[a-fA-F0-9]{64}$")) throw new IOException("更新清单缺少有效的 SHA-256 校验值。");
        foreach (var package in manifest.Incremental ?? []) {
            ValidateUrl(package.DownloadUrl);
            if ((package.FromVersion != "*" && (!Version.TryParse(package.FromVersion, out var from) || from.Build < 0 || from >= version)) || package.Bytes <= 0 || package.Bytes > 1024L * 1024 * 1024 ||
                !Regex.IsMatch(package.Sha256 ?? "", "^[a-fA-F0-9]{64}$") || !Regex.IsMatch(package.RuntimeFingerprint ?? "", "^[a-fA-F0-9]{64}$")) throw new IOException("增量更新清单无效。");
        }
        return manifest;
    }
    public static bool IsNewer(UpdateManifest manifest) => Version.Parse(manifest.Version) > CurrentVersion;
    public static int CleanupInstalledPackages()
    {
        var root = Path.Combine(Paths.UserData, "Updates");
        var removed = 0;
        try
        {
            if (!Directory.Exists(root) || IsLink(Paths.UserData) || IsLink(root)) return 0;
            foreach (var directory in Directory.GetDirectories(root))
            {
                try
                {
                    if (IsLink(directory) || !Version.TryParse(Path.GetFileName(directory), out var version) || version > CurrentVersion) continue;
                    foreach (var name in new[] { "InkstoneSetup.exe", "InkstoneUpdate.zip" }) {
                        var installer = Path.Combine(directory, name);
                        if (File.Exists(installer) && !IsLink(installer)) { File.Delete(installer); removed++; }
                    }
                    foreach (var helper in Directory.GetDirectories(directory, "Apply-*")) {
                        if (IsLink(helper) || !Guid.TryParseExact(Path.GetFileName(helper)[6..], "N", out _)) continue;
                        foreach (var name in new[] { "Inkstone.Updater.exe", "update-plan.json", "update.log" }) {
                            var file = Path.Combine(helper, name);
                            try { if (File.Exists(file) && !IsLink(file)) File.Delete(file); } catch (IOException) { }
                        }
                        if (!Directory.EnumerateFileSystemEntries(helper).Any()) Directory.Delete(helper);
                    }
                    if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return removed;
    }
    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    public async Task<string> DownloadAsync(UpdateManifest manifest, IProgress<double>? progress, CancellationToken cancellation = default)
    {
        if (!IsNewer(manifest)) throw new IOException("该安装包版本不高于当前版本，已阻止降级或重复安装。");
        return await DownloadPayloadAsync(manifest.Version, manifest.DownloadUrl, manifest.Sha256, "InkstoneSetup.exe", false, progress, cancellation);
    }
    private async Task<string> DownloadPayloadAsync(string version, string url, string sha256, string name, bool zip, IProgress<double>? progress, CancellationToken cancellation)
    {
        var uri = ValidateUrl(url); if (!Regex.IsMatch(sha256 ?? "", "^[a-fA-F0-9]{64}$")) throw new IOException("更新包校验值无效。");
        var directory = Path.Combine(Paths.UserData, "Updates", Version.Parse(version).ToString()); Directory.CreateDirectory(directory);
        var output = Path.Combine(directory, name); var temp = output + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation); response.EnsureSuccessStatusCode(); ValidateUrl(response.RequestMessage!.RequestUri!.AbsoluteUri);
            var length = response.Content.Headers.ContentLength;
            const long maxSize = 1024L * 1024 * 1024;
            if (length > maxSize) throw new IOException("更新包超过 1 GB，已停止下载。");
            await using (var input = await response.Content.ReadAsStreamAsync(cancellation))
            await using (var file = File.Create(temp))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[81920]; int n; long total = 0;
                while ((n = await input.ReadAsync(buffer, cancellation)) > 0)
                {
                    total += n; if (total > maxSize) throw new IOException("更新包超过 1 GB。");
                    hash.AppendData(buffer, 0, n); await file.WriteAsync(buffer.AsMemory(0, n), cancellation);
                    progress?.Report(length > 0 ? Math.Min(100, total * 100.0 / length.Value) : -1);
                }
                var actual = Convert.ToHexString(hash.GetHashAndReset());
                if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("更新包 SHA-256 校验失败，文件已拒绝，未启动更新。");
                if (total < 2) throw new IOException("更新包为空。");
                file.Position = 0; if (file.ReadByte() != (zip ? 'P' : 'M') || file.ReadByte() != (zip ? 'K' : 'Z')) throw new IOException("更新包格式不正确。");
            }
            File.Move(temp, output, true); return output;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public void Dispose() => http.Dispose();
}
