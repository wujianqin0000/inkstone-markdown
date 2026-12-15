using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Inkstone;

internal static class ClipboardImages
{
    internal const int MaxBytes = 20 * 1024 * 1024;
    private static readonly string[] PngFormats = ["PNG", "image/png"];
    private static readonly Regex ImageLink = new(@"!\[(?:\\.|[^\]\\\r\n])*\]\(<(?<src>[^<>\r\n]+)>\)", RegexOptions.CultureInvariant);
    private static readonly Regex PastedName = new(@"^clipboard-[a-f0-9]{32}\.png$", RegexOptions.CultureInvariant);

    internal static bool ContainsImage(IDataObject? data) => data is not null &&
        (PngFormats.Any(format => data.GetDataPresent(format, false)) || data.GetDataPresent(DataFormats.Bitmap, true));

    private static void CheckDimensions(long width, long height)
    {
        if (width <= 0 || height <= 0 || width > 64L * 1024 * 1024 / height)
            throw new IOException("截图尺寸过大，请缩小截图后再粘贴（最多 6400 万像素）。");
    }
    private static BitmapSource Detach(BitmapSource source)
    {
        CheckDimensions(source.PixelWidth, source.PixelHeight);
        var pixels = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = checked(source.PixelWidth * 4); var buffer = new byte[checked(stride * source.PixelHeight)];
        pixels.CopyPixels(buffer, stride, 0);
        // A frozen decoded frame can still refer to a decoder owned by the UI thread.
        // Copy pixels into an independent source before encoding on a worker thread.
        var detached = BitmapSource.Create(source.PixelWidth, source.PixelHeight, source.DpiX, source.DpiY, PixelFormats.Bgra32, null, buffer, stride);
        detached.Freeze(); return detached;
    }
    internal static BitmapSource Read(IDataObject data)
    {
        // Snipping Tool and WeChat can expose PNG alongside DIB/Bitmap. Prefer PNG
        // to keep the original colours and transparency; WPF converts native DIB to Bitmap.
        foreach (var format in PngFormats)
        {
            if (!data.GetDataPresent(format, false)) continue;
            try
            {
                var value = data.GetData(format, false);
                using var buffer = new MemoryStream();
                if (value is byte[] bytes) { if (bytes.Length > MaxBytes) throw new IOException("图片超过 20 MB。"); buffer.Write(bytes); }
                else if (value is Stream stream)
                {
                    var position = stream.CanSeek ? stream.Position : (long?)null;
                    try
                    {
                        if (stream.CanSeek) stream.Position = 0;
                        var chunk = new byte[81920]; int n;
                        while ((n = stream.Read(chunk, 0, chunk.Length)) > 0)
                        { if (buffer.Length + n > MaxBytes) throw new IOException("图片超过 20 MB。"); buffer.Write(chunk, 0, n); }
                    }
                    finally { if (position.HasValue) stream.Position = position.Value; }
                }
                else continue;
                if (buffer.Length < 24) continue;
                var header = buffer.GetBuffer();
                if (!header.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10})) continue;
                CheckDimensions(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(16, 4)), System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20, 4)));
                buffer.Position = 0;
                var image = new PngBitmapDecoder(buffer, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                return Detach(image);
            }
            catch (Exception ex) when (ex is NotSupportedException or System.IO.FileFormatException or ArgumentException) { /* Try the native Bitmap representation. */ }
        }
        if (data.GetData(DataFormats.Bitmap, true) is not BitmapSource bitmap) throw new IOException("剪贴板图片无法读取，请重新截图后再试。");
        CheckDimensions(bitmap.PixelWidth, bitmap.PixelHeight);
        bitmap = bitmap.CloneCurrentValue();
        // Some screenshot tools publish a DIB with unused (all-zero) alpha bytes.
        if (bitmap.Format == PixelFormats.Bgra32 || bitmap.Format == PixelFormats.Pbgra32)
        {
            var row = new byte[checked(bitmap.PixelWidth * 4)]; bool alphaUsed = false;
            for (var y = 0; y < bitmap.PixelHeight && !alphaUsed; y++)
            {
                bitmap.CopyPixels(new Int32Rect(0, y, bitmap.PixelWidth, 1), row, row.Length, 0);
                for (var x = 3; x < row.Length; x += 4) if (row[x] != 0) { alphaUsed = true; break; }
            }
            if (!alphaUsed) bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
        }
        return Detach(bitmap);
    }
    internal static byte[] Encode(BitmapSource bitmap)
    {
        CheckDimensions(bitmap.PixelWidth, bitmap.PixelHeight);
        using var buffer = new MemoryStream();
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(buffer);
        if (buffer.Length > MaxBytes) throw new IOException("图片超过 20 MB，请缩小截图后再粘贴。");
        return buffer.ToArray();
    }
    internal static string AssetDirectory(string document) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(document))!, Path.GetFileName(document) + ".assets");
    internal static string RelativeUrl(string directory, string path) => string.Join("/", Path.GetRelativePath(directory, path).Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
    internal static async Task<(string Path, string Url)> WriteAsync(string document, byte[] png)
    {
        if (png.Length > MaxBytes) throw new IOException("图片超过 20 MB。");
        var directory = AssetDirectory(document); Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "clipboard-" + Guid.NewGuid().ToString("N") + ".png"); bool created = false;
        try
        {
            await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            { created = true; await stream.WriteAsync(png); }
            return (path, RelativeUrl(Path.GetDirectoryName(Path.GetFullPath(document))!, path));
        }
        catch { if (created) TryDelete(path); throw; }
    }
    internal static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    internal sealed class SavePlan(string text) : IDisposable
    {
        internal string Text { get; set; } = text;
        internal readonly List<string> Created = [];
        internal bool Committed;
        public void Dispose() { if (!Committed) foreach (var file in Created) TryDelete(file); }
    }
    internal static async Task<SavePlan> PrepareSaveAsync(string text, string sourceDirectory, string document)
    {
        var plan = new SavePlan(text);
        if (string.Equals(Path.GetFullPath(sourceDirectory).TrimEnd('\\'), Path.GetDirectoryName(Path.GetFullPath(document)), StringComparison.OrdinalIgnoreCase)) return plan;
        try
        {
            var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in ImageLink.Matches(text))
            {
                var url = match.Groups["src"].Value;
                if (replacements.ContainsKey(url) || Uri.TryCreate(url, UriKind.Absolute, out _)) continue;
                var relative = Uri.UnescapeDataString(url);
                if (!PastedName.IsMatch(Path.GetFileName(relative))) continue;
                var source = Path.GetFullPath(relative, sourceDirectory);
                if (!File.Exists(source)) throw new FileNotFoundException("粘贴的图片已丢失，另存未完成：" + relative);
                var targetRoot = Path.GetDirectoryName(Path.GetFullPath(document))!;
                var target = Path.GetFullPath(relative, targetRoot);
                // Keep ordinary relative URLs unchanged, so Save As does not break
                // the editor's earlier undo/redo history. Never write above its folder.
                if (!target.StartsWith(targetRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    target = Path.Combine(AssetDirectory(document), Path.GetFileName(source));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target))
                {
                    await using var input = File.OpenRead(source);
                    await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                    plan.Created.Add(target); await input.CopyToAsync(output);
                }
                else
                {
                    await using var input = File.OpenRead(source); await using var output = File.OpenRead(target);
                    var sourceHash = await SHA256.HashDataAsync(input); var targetHash = await SHA256.HashDataAsync(output);
                    if (!sourceHash.SequenceEqual(targetHash)) throw new IOException("图片文件重名，另存未完成：" + target);
                }
                replacements[url] = RelativeUrl(Path.GetDirectoryName(Path.GetFullPath(document))!, target);
            }
            plan.Text = ImageLink.Replace(text, match => replacements.TryGetValue(match.Groups["src"].Value, out var url) ? match.Value.Replace("<" + match.Groups["src"].Value + ">", "<" + url + ">", StringComparison.Ordinal) : match.Value);
            return plan;
        }
        catch { plan.Dispose(); throw; }
    }
}
