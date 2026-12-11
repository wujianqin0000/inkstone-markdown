using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Inkstone;

public sealed partial class UpdateService
{
    public const string UpdateStateName = ".inkstone-update-state.json";
    private sealed record StateFile(string Path, string Sha256, long Size);
    private sealed record InstalledState(int Schema, string Version, string RuntimeFingerprint, StateFile[] Files);
    public static IncrementalPackage? SelectIncremental(UpdateManifest manifest, string? target = null)
    {
        if (!IsNewer(manifest)) return null;
        target ??= AppContext.BaseDirectory;
        try {
            if (!File.Exists(Path.Combine(target, ".inkstone-install")) || !File.Exists(Path.Combine(target, "Inkstone.Updater.exe"))) return null;
            var state = JsonSerializer.Deserialize<InstalledState>(File.ReadAllText(Path.Combine(target, UpdateStateName)), PreviewController.Json);
            if (state?.Schema != 1 || state.Version != CurrentVersion.ToString(3)) return null;
            return manifest.Incremental?.Where(p => p.RuntimeFingerprint == state.RuntimeFingerprint).OrderBy(p => p.FromVersion == state.Version ? 0 : 1).FirstOrDefault(p => p.FromVersion == state.Version || p.FromVersion == "*");
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
    public async Task<string> DownloadIncrementalAsync(UpdateManifest manifest, IncrementalPackage package, IProgress<double>? progress, CancellationToken cancellation = default)
    {
        if (!IsNewer(manifest) || (package.FromVersion != "*" && package.FromVersion != CurrentVersion.ToString(3)) || !(manifest.Incremental ?? []).Contains(package)) throw new IOException("增量包不适用于当前版本。");
        var archive = await DownloadPayloadAsync(manifest.Version, package.DownloadUrl, package.Sha256, "InkstoneUpdate.zip", true, progress, cancellation);
        if (new FileInfo(archive).Length != package.Bytes) { File.Delete(archive); throw new IOException("增量包长度不匹配。"); }
        return archive;
    }
    public static async Task<ProcessStartInfo> PrepareIncrementalAsync(UpdateManifest manifest, IncrementalPackage package, string archive, string? document)
    {
        var target = AppContext.BaseDirectory;
        if (SelectIncremental(manifest) != package) throw new IOException("安装状态已改变，请重新检查更新。");
        var state = JsonSerializer.Deserialize<InstalledState>(await File.ReadAllTextAsync(Path.Combine(target, UpdateStateName)), PreviewController.Json)!;
        var helper = Path.Combine(target, "Inkstone.Updater.exe");
        var expected = state.Files.FirstOrDefault(f => f.Path == "Inkstone.Updater.exe")?.Sha256;
        await using (var input = File.OpenRead(helper))
            if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(input)), expected, StringComparison.OrdinalIgnoreCase)) throw new IOException("本地更新组件校验失败，请使用完整安装包修复。");
        var folder = Path.Combine(Paths.UserData, "Updates", manifest.Version, "Apply-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var executable = Path.Combine(folder, "Inkstone.Updater.exe"); File.Copy(helper, executable);
        var plan = Path.Combine(folder, "update-plan.json");
        using var process = Process.GetCurrentProcess();
        await DocumentFiles.WriteAtomicAsync(plan, JsonSerializer.Serialize(new {
            target, archive = Path.GetFullPath(archive), sha256 = package.Sha256, fromVersion = CurrentVersion.ToString(3), version = manifest.Version,
            parentId = process.Id, parentStarted = process.StartTime.ToUniversalTime().Ticks,
            restart = true, restartArguments = document is not null ? new[] { document } : Array.Empty<string>(), silent = false
        }, PreviewController.Json), new System.Text.UTF8Encoding(false));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--apply"); start.ArgumentList.Add(plan); return start;
    }
}
