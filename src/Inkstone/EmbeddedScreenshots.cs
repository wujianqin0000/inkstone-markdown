using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Inkstone;

// Keep the full PNG in the document session, including while a paste can be redone.
// Only ordinary Markdown data URLs cross the save/copy boundary.
internal sealed class EmbeddedScreenshots
{
    internal const int DocumentLimit = 32 * 1024 * 1024;
    private const string Prefix = "data:image/png;base64,";
    private static readonly Regex Inline = new(@"(?<=\(<)data:image/png;base64,[A-Za-z0-9+/]+=*(?=>\))", RegexOptions.CultureInvariant);
    private static readonly Regex Token = new(@"inkstone-png-[a-f0-9]{32}\.png", RegexOptions.CultureInvariant);
    private readonly Dictionary<string, string> pngs = new(StringComparer.Ordinal);

    internal string Add(string data)
    {
        var key = "inkstone-png-" + Guid.NewGuid().ToString("N") + ".png";
        pngs.Add(key, data);
        return key;
    }

    internal static string ToDataUrl(byte[] png) => Prefix + Convert.ToBase64String(png);
    internal string? Resolve(string key) => pngs.GetValueOrDefault(key);
    internal void Remove(string key) => pngs.Remove(key);

    internal string Compact(string text)
    {
        if (!text.Contains(Prefix, StringComparison.Ordinal)) return text;
        return Inline.Replace(text, match => Add(match.Value));
    }

    internal string Expand(string text)
    {
        if (pngs.Count == 0) return text;
        long length = text.Length;
        return Token.Replace(text, match =>
        {
            if (!pngs.TryGetValue(match.Value, out var data)) return match.Value;
            length += data.Length - match.Length;
            if (length > DocumentLimit) throw TooLarge();
            return data;
        });
    }

    internal string Serialize(string source, Encoding encoding, string newline)
    {
        var text = Expand(source.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", newline));
        if (encoding.GetByteCount(text) + encoding.GetPreamble().Length > DocumentLimit) throw TooLarge();
        return text;
    }

    private static IOException TooLarge() => new("嵌入截图后文档超过 32 MB，请缩小截图或拆分文档。当前编辑内容仍保留。");
}
