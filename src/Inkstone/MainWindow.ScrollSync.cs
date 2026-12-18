using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Inkstone;

public partial class MainWindow
{
    private int scrollGeneration;
    private void CancelPreviewScroll() { scrollGeneration++; applyingPreviewScroll = false; }
    private void UpdateLineStarts(int previousLength, TextChange? change)
    {
        List<int> starts;
        if (change is not null &&
            previousLength + change.AddedLength - change.RemovedLength == editorText.Length)
        {
            // Ordinary typing only scans inserted text, not the entire document.
            var offset = change.Offset; var removedEnd = offset + change.RemovedLength;
            var next = LogicalLine(offset) + 1;
            if ((next >= lineStarts.Length || lineStarts[next] > removedEnd) &&
                !editorText.AsSpan(offset, change.AddedLength).Contains('\n'))
            {
                var delta = change.AddedLength - change.RemovedLength;
                if (delta != 0) for (var i = next; i < lineStarts.Length; i++) lineStarts[i] += delta;
                return;
            }
            starts = new(lineStarts.Length + 8);
            foreach (var start in lineStarts) { if (start > offset) break; starts.Add(start); }
            for (var i = offset; i < offset + change.AddedLength; i++) if (editorText[i] == '\n') starts.Add(i + 1);
            foreach (var start in lineStarts) if (start > removedEnd) starts.Add(start + change.AddedLength - change.RemovedLength);
        }
        else
        {
            starts = new(lineStarts.Length + 8) { 0 };
            for (var i = 0; i < editorText.Length; i++) if (editorText[i] == '\n') starts.Add(i + 1);
        }
        lineStarts = starts.ToArray();
    }
    private int LogicalLine(int character)
    {
        var index = Array.BinarySearch(lineStarts, character);
        return index >= 0 ? index : Math.Max(0, ~index - 1);
    }
    private void ScheduleScrollSync()
    {
        if (editing && !aligningModeScroll && !applyingPreviewScroll && !scrollSync.IsEnabled) scrollSync.Start();
    }
    private void Editor_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        PositionSourceHighlight();
        if (e.VerticalChange != 0 || e.ViewportHeightChange != 0 || e.ExtentHeightChange != 0) ScheduleScrollSync();
    }
    private SourceRange? highlightedSource;
    private void ClearSourceHighlight()
    {
        if (highlightedSource is null) return;
        highlightedSource = null;
        SourceHighlight.BeginAnimation(OpacityProperty, null);
        SourceHighlight.Visibility = Visibility.Collapsed;
    }
    private void HighlightSource(SourceRange range)
    {
        if (!editing || busy || range.Revision != previewRevision || renderedText != editorText ||
            range.Start < 0 || range.End <= range.Start || range.End > lineStarts.Length) return;
        ClearSourceHighlight();
        highlightedSource = range;
        PositionSourceHighlight(reveal: true);
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromSeconds(2) };
        fade.Completed += (_, _) => { if (ReferenceEquals(highlightedSource, range)) ClearSourceHighlight(); };
        SourceHighlight.BeginAnimation(OpacityProperty, fade);
    }
    private void PositionSourceHighlight(bool reveal = false)
    {
        if (highlightedSource is not { } range) return;
        // The parser uses zero-based lines and an exclusive end. Exclude the final line break.
        var start = lineStarts[range.Start];
        var end = range.End < lineStarts.Length ? lineStarts[range.End] : editorText.Length;
        while (end > start && editorText[end - 1] is '\n' or '\r') end--;
        var first = Editor.GetRectFromCharacterIndex(start);
        var last = Editor.GetRectFromCharacterIndex(Math.Max(start, end - 1));
        if (first.IsEmpty || last.IsEmpty) return;
        var top = Editor.Padding.Top;
        var bottom = Editor.ActualHeight - Editor.Padding.Bottom;
        if (reveal && (first.Top >= bottom || last.Bottom <= top ||
            (last.Bottom - first.Top <= bottom - top && (first.Top < top || last.Bottom > bottom))))
        {
            // Do not echo this source-only movement back to the preview.
            var generation = ++scrollGeneration;
            applyingPreviewScroll = true;
            scrollSync.Stop();
            Editor.ScrollToVerticalOffset(Math.Max(0, Editor.VerticalOffset + first.Top - top - first.Height));
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => {
                if (generation == scrollGeneration) applyingPreviewScroll = false;
            }));
        }
        var y = Math.Max(top, first.Top);
        Canvas.SetTop(SourceHighlight, y);
        SourceHighlight.Height = Math.Max(0, Math.Min(bottom, last.Bottom) - y);
        SourceHighlight.Visibility = SourceHighlight.Height > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private (double Line, string? Edge) SourceScrollPosition()
    {
        if (Editor.VerticalOffset < 1) return (0, "top");
        if (Editor.ExtentHeight > Editor.ViewportHeight && Editor.VerticalOffset >= Editor.ExtentHeight - Editor.ViewportHeight - 1)
            return (lineStarts.Length, "bottom");
        var visualLine = Editor.GetFirstVisibleLineIndex();
        var character = visualLine < 0 ? 0 : Math.Max(0, Editor.GetCharacterIndexFromLineIndex(visualLine));
        var line = LogicalLine(character);
        var end = line + 1 < lineStarts.Length ? lineStarts[line + 1] : editorText.Length;
        var rect = Editor.GetRectFromCharacterIndex(character);
        var fraction = rect.IsEmpty || rect.Height <= 0 ? 0 : Math.Clamp((Editor.Padding.Top - rect.Top) / rect.Height, 0, 1);
        var next = visualLine + 1 < Editor.LineCount ? Editor.GetCharacterIndexFromLineIndex(visualLine + 1) : end;
        var offset = character - lineStarts[line] + fraction * Math.Max(0, Math.Min(next, end) - character);
        return (line + offset / Math.Max(1, end - lineStarts[line]), null);
    }
    private void SyncSourceScroll()
    {
        if (!editing || aligningModeScroll || applyingPreviewScroll || preview is null || renderedText != editorText) return;
        var position = SourceScrollPosition();
        preview.SyncSourceScroll(previewRevision, position.Line, position.Edge);
    }
    private void Preview_Scrolled(PreviewScroll position)
    {
        if (!editing || position.Revision != previewRevision || renderedText != editorText || !double.IsFinite(position.Line)) return;
        aligningModeScroll = false;
        var generation = ++scrollGeneration;
        int? targetCharacter = null;
        applyingPreviewScroll = true; scrollSync.Stop();
        try
        {
            if (position.Edge == "top") Editor.ScrollToVerticalOffset(0);
            else if (position.Edge == "bottom") Editor.ScrollToEnd();
            else
            {
                var line = Math.Clamp((int)position.Line, 0, lineStarts.Length - 1);
                var end = line + 1 < lineStarts.Length ? lineStarts[line + 1] : editorText.Length;
                var character = lineStarts[line] + (int)(Math.Clamp(position.Line - line, 0, 1) * Math.Max(0, end - lineStarts[line] - 1));
                targetCharacter = character;
                var visual = Editor.GetLineIndexFromCharacterIndex(character);
                if (visual >= 0) Editor.ScrollToLine(visual);
            }
        }
        finally
        {
            // ScrollToLine only makes a line visible. Align it with the viewport top
            // after layout, without moving the caret or feeding the change back.
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                if (generation != scrollGeneration) return;
                if (targetCharacter is int character && character <= editorText.Length) {
                    var rect = Editor.GetRectFromCharacterIndex(character);
                    if (!rect.IsEmpty) Editor.ScrollToVerticalOffset(Editor.VerticalOffset + rect.Top - Editor.Padding.Top);
                }
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => {
                    if (generation == scrollGeneration) applyingPreviewScroll = false;
                }));
            }));
        }
    }
}
