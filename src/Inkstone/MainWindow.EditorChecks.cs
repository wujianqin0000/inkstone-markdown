using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace Inkstone;

public partial class MainWindow
{
    private async Task VerifyEditorAsync()
    {
        var output = Path.GetFullPath(VerificationOutput); Directory.CreateDirectory(output);
        var checks = new List<string>();
        void Check(bool value, string label) { if (!value) throw new IOException(label); checks.Add(label); }
        async Task<JsonElement> Diagnostics() => JsonDocument.Parse(await preview!.DiagnosticsAsync()).RootElement.Clone();
        async Task ClickSource(string selector, int start, int end)
        {
            var old = highlightedSource;
            var clicked = await Preview.ExecuteScriptAsync($"(()=>{{const el=document.querySelector('{selector}');if(!el)return false;el.dispatchEvent(new MouseEvent('click',{{bubbles:true}}));return true;}})()");
            if (clicked != "true") throw new IOException("Missing preview target " + selector);
            await WaitUntil(() => Task.FromResult(highlightedSource != null && !ReferenceEquals(old, highlightedSource)), selector);
            Check(highlightedSource == new SourceRange(previewRevision, start, end), $"click {selector} highlights source lines [{start},{end})");
        }
        async Task WaitUntil(Func<Task<bool>> condition, string label)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(20)) { if (!applyingPreviewScroll && await condition()) return; await Task.Delay(40); }
            throw new IOException("Timed out: " + label + "\n" + await preview!.DiagnosticsAsync() + "\nsource=" + SourceScrollPosition());
        }
        var text = new StringBuilder("# 长文档同步验收\n\n");
        var paragraph = string.Concat(Enumerable.Repeat("中文长段落包含 Markdown **加粗**、链接和自动换行，验证两侧宽度不同时仍按内容定位。", 24));
        for (var i = 0; i < 360; i++)
        {
            text.Append($"## 第 {i} 节\n\n{paragraph}\n\n- 列表项目 {i}\n- 第二项\n\n```csharp\nvar value = 123;\n```\n\n");
            if (i % 20 == 0) text.Append("公式：$E=mc^2$。\n\n");
            if (i % 120 == 0) text.Append("```mermaid\nflowchart TD\n A[开始] --> B[完成]\n```\n\n");
        }
        text.Append("END_LARGE_DOCUMENT\n");
        Editor.Text = text.ToString(); savedText = editorText; baseDirectory = Path.Combine(AppContext.BaseDirectory, "Samples");
        SetEditingMode(true); DocumentLayout.UpdateLayout();
        var initialWatch = Stopwatch.StartNew(); await RefreshPreviewAsync(); initialWatch.Stop(); debounce.Stop();
        Check(editorText.Length > 400_000, "large fixture exceeds 400000 characters with wrapped Chinese paragraphs");
        var initial = await Diagnostics();
        Check(initial.GetProperty("rasterizations").GetInt32() == 0 && initial.GetProperty("snapshots").GetInt32() == 0, "live preview does not rasterize diagrams or transfer export snapshots");
        Check(initial.GetProperty("diagramRenders").GetInt32() == 3, "all three diagrams appear in the initial live preview");
        async Task CheckSourcePosition(double fraction)
        {
            var line = (int)(lineStarts.Length * fraction);
            Editor.ScrollToLine(Editor.GetLineIndexFromCharacterIndex(lineStarts[line]));
            await Task.Delay(100);
            var actual = SourceScrollPosition();
            await WaitUntil(async () => Math.Abs((await Diagnostics()).GetProperty("line").GetDouble() - actual.Line) < 2.5, "source to preview " + fraction);
            Check(true, "source scroll follows document content at " + fraction);
        }
        await CheckSourcePosition(.2); await CheckSourcePosition(.55); await CheckSourcePosition(.8);
        var paragraphStart = editorText.IndexOf(paragraph, StringComparison.Ordinal);
        var paragraphLine = LogicalLine(paragraphStart);
        Editor.ScrollToLine(Editor.GetLineIndexFromCharacterIndex(paragraphStart + paragraph.Length / 2)); await Task.Delay(180);
        var sourceFraction = SourceScrollPosition().Line - paragraphLine;
        var paragraphView = JsonDocument.Parse(await Preview.ExecuteScriptAsync("(()=>{const p=document.querySelector('#content>p'),r=p.getBoundingClientRect();return {fraction:-r.top/r.height}})()")).RootElement;
        Check(Math.Abs(paragraphView.GetProperty("fraction").GetDouble() - sourceFraction) < .04, "wrapped paragraph scroll preserves its position within the paragraph");
        await Preview.ExecuteScriptAsync("(()=>{const p=document.querySelector('#content>p'),r=p.getBoundingClientRect();window.scrollTo(0,scrollY+r.top+r.height*.6)})()");
        await WaitUntil(() => Task.FromResult(Math.Abs(SourceScrollPosition().Line - paragraphLine - .6) < .04), "preview wrapped paragraph");
        Check(true, "preview position inside a long paragraph maps back to its wrapped source lines");
        await Preview.ExecuteScriptAsync("window.ink.scrollTo('第-90-节')");
        var headingLine = lineStarts.Select((offset, index) => (offset, index)).First(p => editorText.AsSpan(p.offset).StartsWith("## 第 90 节\n")).index;
        await WaitUntil(() => Task.FromResult(Math.Abs(SourceScrollPosition().Line - headingLine) < 3), "preview to source heading");
        Check(true, "preview scroll moves the source to the corresponding heading");
        Check(!Dirty && Editor.CaretIndex == 0, "scroll synchronization leaves document and caret unchanged");
        Editor.ScrollToEnd();
        await WaitUntil(async () => (await Diagnostics()).GetProperty("edge").GetString() == "bottom", "source bottom");
        Check(true, "source bottom aligns with preview bottom");
        await Preview.ExecuteScriptAsync("window.scrollTo(0,0)");
        await WaitUntil(() => Task.FromResult(Editor.VerticalOffset < 1), "preview top");
        Check(true, "preview top aligns with source top");
        SourceColumn.Width = new System.Windows.GridLength(340); DocumentLayout.UpdateLayout();
        await CheckSourcePosition(.4);
        SetZoom(1.2); await Task.Delay(150); await CheckSourcePosition(.65); SetZoom(1);
        Check(true, "content mapping survives unequal pane widths and zoom changes");
        var beforeBurst = await Diagnostics();
        var editIndex = editorText.IndexOf("中文长段落", StringComparison.Ordinal);
        var renders = new List<Task>();
        var burstWatch = Stopwatch.StartNew();
        for (var i = 0; i < 40; i++)
        {
            Editor.Select(editIndex, 1); Editor.SelectedText = i % 2 == 0 ? "甲" : "乙";
            renders.Add(RefreshPreviewAsync());
        }
        debounce.Stop(); await Task.WhenAll(renders); burstWatch.Stop();
        var afterBurst = await Diagnostics();
        Check(afterBurst.GetProperty("receivedCharacters").GetInt32() - beforeBurst.GetProperty("receivedCharacters").GetInt32() == 1, "only the changed character crosses the preview bridge");
        Check(await Preview.ExecuteScriptAsync("document.querySelector('#content>p').textContent.startsWith('乙文长段落')") == "true", "preview DOM contains the latest replacement");
        Check(afterBurst.GetProperty("parses").GetInt32() - beforeBurst.GetProperty("parses").GetInt32() <= 2, "forty rapid edits coalesce into the newest preview instead of a render backlog");
        Check(renderedText == editorText && editorText[editIndex] == '乙', "latest edit is rendered without stale content");
        Check(afterBurst.GetProperty("reusedBlocks").GetInt32() > beforeBurst.GetProperty("reusedBlocks").GetInt32() + 1000, "unchanged document blocks are reused during editing");
        Check(afterBurst.GetProperty("diagramRenders").GetInt32() == initial.GetProperty("diagramRenders").GetInt32(), "unrelated edits do not re-render existing diagrams");
        Check(afterBurst.GetProperty("rasterizations").GetInt32() == 0 && afterBurst.GetProperty("snapshots").GetInt32() == 0, "rapid editing still avoids export-only work");
        Editor.Undo(); debounce.Stop(); await RefreshPreviewAsync();
        Check(editorText[editIndex] == '甲', "undo remains available after coalesced preview updates");
        Editor.Select(editIndex, 1); Editor.SelectedText = "丙";
        var inFlight = RefreshPreviewAsync(); await Task.Delay(10);
        Editor.Select(editIndex, 1); Editor.SelectedText = "丁\n新增一行\n";
        var latest = RefreshPreviewAsync(); debounce.Stop(); await Task.WhenAll(inFlight, latest);
        Check(renderedText == editorText && editorText.Contains("丁\n新增一行\n"), "editing during an active render keeps only the newest content");
        var expectedLines = new List<int> { 0 };
        for (var i = 0; i < editorText.Length; i++) if (editorText[i] == '\n') expectedLines.Add(i + 1);
        Check(lineStarts.SequenceEqual(expectedLines), "incremental source mapping remains correct after multiline replacement");
        await CheckSourcePosition(.45);
        SetEditingMode(false); var sourceOffset = Editor.VerticalOffset;
        await Preview.ExecuteScriptAsync("window.ink.scrollTo('第-210-节')"); await Task.Delay(120);
        Check(Math.Abs(Editor.VerticalOffset - sourceOffset) < 1, "reading mode scroll does not move the hidden source pane");
        SetEditingMode(true);
        await WaitUntil(async () => !aligningModeScroll && Math.Abs(SourceScrollPosition().Line - (await Diagnostics()).GetProperty("line").GetDouble()) < 3, "return to editing");
        Check(true, "returning from reading aligns the source to the current preview position");
        Check(await preview!.FindAsync("END_LARGE_DOCUMENT"), "large preview retains its final content");
        await preview.CaptureAsync(Path.Combine(output, "large-preview.png"));
        var export = await preview.RenderAsync(editorText, baseDirectory);
        Check(export.Diagrams.Length == 3 && export.Diagrams.All(d => d.Png is not null), "explicit export prepares all diagram PNGs");
        Check(!export.Html.Contains("data-ink-") && export.Html.Contains("END_LARGE_DOCUMENT"), "export excludes source mapping metadata and preserves final content");
        Check(export.Warnings.Length == 0, "large document renders and exports without warnings");
        var largeAfterExport = await Diagnostics();
        var imageDirectory = Path.Combine(output, "image-recovery"); Directory.CreateDirectory(imageDirectory);
        baseDirectory = imageDirectory; Editor.Text = "# 图片恢复\n\n![替代文字](recover.png)\n";
        await RefreshPreviewAsync(); debounce.Stop();
        Check(previewWarnings.Length == 1, "missing image is reported in live preview");
        Editor.AppendText("\n普通内容修改\n"); await RefreshPreviewAsync(); debounce.Stop();
        Check(previewWarnings.Length == 1, "reusing an unchanged failed image does not hide its warning");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Samples", "images", "测试图片.png"), Path.Combine(imageDirectory, "recover.png"), true);
        var recovered = await preview.RenderAsync(editorText, baseDirectory);
        Check(recovered.Images.Length == 1 && recovered.Warnings.Length == 0 && recovered.Html.Contains("替代文字"), "export retries a repaired local image and clears its obsolete warning");
        var evidence = Directory.CreateDirectory(Path.Combine(imageDirectory, "evidence")).FullName;
        var jpeg = new System.Windows.Media.Imaging.JpegBitmapEncoder();
        jpeg.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(Path.Combine(imageDirectory, "recover.png"))));
        var beforeImage = Path.Combine(evidence, "452942_07-38.00.jpg");
        using (var file = File.Create(beforeImage)) jpeg.Save(file);
        File.Copy(beforeImage, Path.Combine(evidence, "切换 后.JPG"));
        var table = "| 任务 | 对照 |\n|---|---|\n| 452942 | [切换前](evidence/452942_07-38.00.jpg) / [切换后](<evidence/切换 后.JPG>) |\n\n"
            + "[缺失](evidence/missing.jpg) [网页](https://example.com/test.jpg) [文档](readme.md) [上级](../private.png) [![已有缩略图](recover.png)](evidence/452942_07-38.00.jpg)";
        Editor.Text = table;
        await RefreshPreviewAsync();
        await WaitUntil(async () => await Preview.ExecuteScriptAsync("Array.from(document.querySelectorAll('td .link-thumbnail')).filter(i=>i.naturalWidth>0).length") == "2", "relative JPG links in table");
        Check(await Preview.ExecuteScriptAsync("document.querySelectorAll('.link-thumbnail').length===3 && document.querySelector('td').parentNode.textContent.includes('切换前')") == "true", "table labels remain and external, parent, document and wrapped image links are not converted");
        await WaitUntil(async () => await Preview.ExecuteScriptAsync("document.querySelector('p .link-thumbnail').alt==='图片不可用'") == "true", "missing link fallback");
        await Preview.ExecuteScriptAsync("document.querySelector('td a').click()");
        Check(await Preview.ExecuteScriptAsync("document.querySelector('dialog').open && document.querySelector('dialog img').src.startsWith('data:image/jpeg')") == "true", "click opens a local JPEG viewer");
        await Preview.ExecuteScriptAsync("document.querySelector('dialog button').click()");
        Check(await Preview.ExecuteScriptAsync("!document.querySelector('dialog').open") == "true" && Editor.Text == table, "viewer closes without modifying Markdown");
        await preview.CaptureAsync(Path.Combine(output, "linked-images.png"));
        var linked = await preview.RenderAsync(editorText, baseDirectory);
        Check(linked.Images.Count(i => i.Linked) == 2 && linked.Warnings.Any(w => w.Contains("missing.jpg")), "missing linked picture warns without suppressing valid images");
        bool blocked = false;
        try { HtmlShare.Build(exporter!, linked); }
        catch (IOException) { blocked = true; }
        Check(blocked, "missing linked pictures block incomplete sharing");
        var exportTable = table.Split("\n\n")[0] + "\n\n[网页](https://example.com/test.jpg)\n\n" +
            string.Concat(Enumerable.Repeat("滚动区域\n\n", 55)) + "[页尾](evidence/452942_07-38.00.jpg)";
        var complete = await preview.RenderAsync(exportTable, baseDirectory);
        var share = HtmlShare.Build(exporter!, complete);
        Check(complete.Images.Count(i => i.Linked) == 3 && share.Split("data:image/jpeg;base64,").Length == 4 &&
              share.Contains("切换前") && share.Contains("切换后") && share.Contains("页尾") && share.Contains("https://example.com/test.jpg") &&
              !share.Contains("evidence/") && !share.Contains("link-thumbnail\""), "share embeds table and offscreen pictures without local paths, retaining normal links");
        await File.WriteAllTextAsync(Path.Combine(imageDirectory, "linked.md"), exportTable);
        Editor.Text = "[引用链接][目标]\n\n[目标]: https://example.com/first\n"; await RefreshPreviewAsync(); debounce.Stop();
        Editor.Text = editorText.Replace("example.com/first", "example.com/second"); await RefreshPreviewAsync(); debounce.Stop();
        var references = await preview.RenderAsync(editorText, baseDirectory);
        Check(references.Html.Contains("https://example.com/second") && !references.Html.Contains("https://example.com/first"), "reference definition changes update earlier cached paragraphs");
        Editor.Text = "标题😄文字"; await RefreshPreviewAsync();
        Editor.Text = "标题😅文字"; await RefreshPreviewAsync();
        Check(await preview.FindAsync("标题😅文字"), "partial UTF-16 matches preserve emoji");
        Editor.Text = "# 标题\n\n正文 **加粗**\n换行 [跳转](#标题)\n\n- 第一项\n- 第二项\n\n| 表头 |\n| --- |\n| 表格 |\n\n```js\nconst n = 1;\n```\n\n$$\nx^2\n$$\n\n```mermaid\nflowchart TD\n A --> B\n```\n\n![图片](recover.png)\n\n"
            + string.Concat(Enumerable.Repeat("重复内容\n\n", 100)) + "## 末尾";
        await RefreshPreviewAsync();
        Editor.Select(2, 2);
        var caret = Editor.CaretIndex;
        var originalText = Editor.Text;
        await ClickSource("h1", 0, 1);
        await ClickSource("p strong", 2, 4);
        Check(SourceHighlight.IsVisible && SourceHighlight.ActualWidth > 0 && SourceHighlight.Height > Editor.FontSize * 2, "wrapped source occupies a visible multiline overlay");
        await ClickSource("li:first-child", 5, 6);
        await ClickSource("tbody td", 10, 11);
        await ClickSource("pre code", 12, 15);
        await ClickSource(".math-display .katex", 16, 19);
        await ClickSource(".diagram svg", 20, 24);
        await ClickSource("img", 25, 26);
        var prior = highlightedSource;
        await Preview.ExecuteScriptAsync("getSelection().selectAllChildren(document.querySelector('strong')); document.querySelector('strong').click(); getSelection().removeAllRanges(); document.querySelector('p a').click()");
        await Task.Delay(100);
        Check(ReferenceEquals(prior, highlightedSource), "text selection and link clicks leave the highlight unchanged");
        var previewY = (await Diagnostics()).GetProperty("scrollY").GetDouble();
        await ClickSource("h2", 227, 228);
        await WaitUntil(() => Task.FromResult(SourceHighlight.IsVisible && Editor.VerticalOffset > 0), "reveal offscreen source");
        await Task.Delay(120);
        var headingRect = Editor.GetRectFromCharacterIndex(lineStarts[227]);
        Check(Math.Abs(System.Windows.Controls.Canvas.GetTop(SourceHighlight) - headingRect.Top) < 1, "overlay follows the revealed heading");
        Check(Editor.CaretIndex == caret && Editor.SelectionStart == 2 && Editor.SelectionLength == 2 && Editor.Text == originalText, "highlight preserves caret, selection and source");
        var afterY = (await Diagnostics()).GetProperty("scrollY").GetDouble();
        Check(Math.Abs(afterY - previewY) < 1, $"source reveal does not move preview ({previewY} to {afterY})");
        await Task.Delay(2500);
        Check(!SourceHighlight.IsVisible && highlightedSource is null, "source highlight fades away");
        Editor.Text = "前言\n\n" + originalText;
        await RefreshPreviewAsync();
        await ClickSource("p strong", 4, 6);
        Editor.AppendText("!");
        Check(highlightedSource is null, "editing immediately clears the old source highlight");
        await RefreshPreviewAsync();
        SetEditingMode(false);
        await Preview.ExecuteScriptAsync("document.querySelector('h1').click()");
        await Task.Delay(100);
        Check(highlightedSource is null, "reading mode ignores preview source clicks");
        Editor.Text = ""; await RefreshPreviewAsync(); debounce.Stop();
        Check(previewWarnings.Length == 0 && Outline.Items.Count == 0 && !OutlinePanel.IsVisible, "clearing the document removes previous preview content and headings");
        await File.WriteAllTextAsync(Path.Combine(output, "editor-report.json"), JsonSerializer.Serialize(new { status = "passed", checks, characters = text.Length, initialMilliseconds = initialWatch.ElapsedMilliseconds, fortyEditsMilliseconds = burstWatch.ElapsedMilliseconds, initial, afterBurst, largeAfterExport, final = await Diagnostics() }, new JsonSerializerOptions { WriteIndented = true }));
        closingApproved = true; System.Windows.Application.Current.Shutdown(0);
    }
}
