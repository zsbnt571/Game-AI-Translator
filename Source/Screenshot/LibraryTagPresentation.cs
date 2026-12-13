using System.Globalization;
using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed record LibraryDisplayTag(string Group, string GroupName, string Text)
{
    // A category named "1" is user content, not an overflow counter.
    // Add context only when rendering; never rename the saved category.
    internal string DisplayText => Group == LibraryTagStore.Legacy ? UiLanguage.Text("分类") + " · " + Text : Text;
}

// A read-only projection. Displaying a game must never create or rewrite tags.
internal static class LibraryTagPresentation
{
    internal static LibraryDisplayTag[] ForGame(LibraryTagDocument document, RecentGame game,
        LibraryAnnotation annotation, string engine, LibraryPreferences preferences)
    {
        var tags = new List<LibraryDisplayTag>();
        foreach (var group in document.Groups.OrderBy(g => g.Id == "rating" ? 0 : g.Id == LibraryTagStore.Development ? 1 : 2))
            foreach (var value in group.Values.Where(v => LibraryTagStore.Assigned(document, game.Id, group.Id).Contains(v.Id)))
                tags.Add(new(group.Id, LibraryTagStore.DisplayName(group), LibraryTagStore.DisplayName(value)));
        if (!string.IsNullOrWhiteSpace(engine) && engine != "待识别")
            tags.Add(new(LibraryTagStore.Engine, UiLanguage.Text("引擎"), LibraryDisplayText.Engine(engine)));
        foreach (var value in LibraryCategories.Tokens(annotation.Tags).Concat(LibraryCategories.LegacyCollections(preferences)
            .Where(f => LibraryFolders.Contains(f, game)).Select(f => f.Name)).Distinct(StringComparer.Ordinal))
            tags.Add(new(LibraryTagStore.Legacy, UiLanguage.Text("原有分类"), value));
        return tags.ToArray();
    }
}

internal sealed record LibraryTagChip(LibraryDisplayTag? Tag, string Text, W.Rect Bounds);
internal sealed record LibraryTagLayout(LibraryTagChip[] Chips, double Height, int Hidden)
{
    internal const double Gap = 5;
    internal static M.FormattedText Text(string text, M.Typeface face, double size, double dpi, double maxWidth = double.PositiveInfinity)
    {
        var result = new M.FormattedText(text, CultureInfo.CurrentUICulture, W.FlowDirection.LeftToRight, face, size, M.Brushes.Black, dpi);
        if (double.IsFinite(maxWidth)) result.MaxTextWidth = Math.Max(1, maxWidth);
        return result;
    }
    internal static LibraryTagLayout Create(IReadOnlyList<LibraryDisplayTag> tags, double width, M.Typeface face, double size, double dpi, bool wrap)
    {
        if (tags.Count == 0 || width < 1) return new([], 0, 0);
        double height = Math.Ceiling(Text("Ag国", face, size, dpi).Height) + 6;
        var widths = tags.Select(t => Math.Ceiling(Text(t.DisplayText, face, size, dpi).WidthIncludingTrailingWhitespace) + 16).ToArray();
        var chips = new List<LibraryTagChip>();
        if (wrap)
        {
            double x = 0, y = 0, rowHeight = height;
            for (int i = 0; i < tags.Count; i++)
            {
                double w = Math.Min(width, widths[i]);
                double h = widths[i] > width ? Math.Ceiling(Text(tags[i].DisplayText, face, size, dpi, width - 16).Height) + 6 : height;
                if (x > 0 && x + w > width) { x = 0; y += rowHeight + Gap; rowHeight = height; }
                chips.Add(new(tags[i], tags[i].DisplayText, new(x, y, w, h))); x += w + Gap; rowHeight = Math.Max(rowHeight, h);
            }
            return new(chips.ToArray(), y + rowHeight, 0);
        }
        // First try every tag; only reserve +N if the measured row really overflows.
        int visible = tags.Count;
        double total = widths.Sum() + Math.Max(0, visible - 1) * Gap;
        double moreWidth = 0;
        if (total > width)
        {
            while (visible > 0)
            {
                visible--;
                moreWidth = Math.Ceiling(Text("+" + (tags.Count - visible), face, size, dpi).WidthIncludingTrailingWhitespace) + 16;
                if (widths.Take(visible).Sum() + visible * Gap + moreWidth <= width) break;
            }
        }
        double left = 0;
        for (int i = 0; i < visible; i++) { chips.Add(new(tags[i], tags[i].DisplayText, new(left, 0, widths[i], height))); left += widths[i] + Gap; }
        int hidden = tags.Count - visible;
        if (hidden > 0) chips.Add(new(null, "+" + hidden, new(left, 0, Math.Min(width, moreWidth), height)));
        return new(chips.ToArray(), height, hidden);
    }
}

// Full tag lists wrap in popups. The detail header uses WpfGameTagLine.
internal sealed class WpfGameTags : C.WrapPanel
{
    private LibraryDisplayTag[] previous = [];
    private ThemePalette? palette;
    internal WpfGameTags() { Margin = new(0, 10, 0, 0); }
    internal void SetTags(LibraryDisplayTag[] tags,ThemePalette? previewPalette=null)
    {
        var effective=previewPalette??UiTheme.Current;
        if (tags.SequenceEqual(previous) && palette == effective) return;
        previous = tags; palette = effective; Children.Clear();
        Visibility = tags.Length == 0 ? W.Visibility.Collapsed : W.Visibility.Visible;
        foreach (var tag in tags)
        {
            var chip=Chip(tag);chip.Background=WpfDrawing.Brush(effective.Secondary);chip.BorderBrush=WpfDrawing.Brush(effective.Border);
            ((C.TextBlock)chip.Child).Foreground=WpfDrawing.Brush(tag.Group=="rating"?effective.Accent:effective.Text);Children.Add(chip);
        }
    }
    internal static M.Brush ChipBackground(bool coverOverlay) => WpfDrawing.Brush(coverOverlay ? Color.FromArgb(192, 20, 27, 38) : UiTheme.Current.Secondary);
    internal static M.Brush ChipBorder(bool coverOverlay) => WpfDrawing.Brush(coverOverlay ? Color.FromArgb(100, 220, 230, 244) : UiTheme.Current.Border);
    internal static M.Brush ChipForeground(bool coverOverlay, bool rating = false) => WpfDrawing.Brush(coverOverlay
        ? (rating ? Color.FromArgb(174, 211, 255) : Color.FromArgb(245, 247, 250))
        : (rating ? UiTheme.Current.Accent : UiTheme.Current.Text));
    internal static C.Border Chip(LibraryDisplayTag tag, bool coverOverlay = false)
    {
            var text = new C.TextBlock { Text = tag.DisplayText, TextWrapping = W.TextWrapping.Wrap, FontSize = 12,
                Foreground = ChipForeground(coverOverlay, tag.Group == "rating") };
            var chip = new C.Border { Child = text, CornerRadius = new(5), BorderThickness = new(1),
                Background = ChipBackground(coverOverlay), BorderBrush = ChipBorder(coverOverlay),
                Padding = new(8, 3, 8, 3), Margin = new(0, 0, 6, 6), ToolTip = tag.GroupName + ": " + tag.Text };
            W.Automation.AutomationProperties.SetName(chip, tag.GroupName + ": " + tag.Text);
            return chip;
    }
    protected override W.Size MeasureOverride(W.Size available)
    {
        foreach (W.FrameworkElement child in Children) child.MaxWidth = double.IsFinite(available.Width) ? Math.Max(24, available.Width - 6) : double.PositiveInfinity;
        return base.MeasureOverride(available);
    }
}
