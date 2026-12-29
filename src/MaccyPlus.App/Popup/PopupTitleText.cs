using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaccyPlus.Core;
using PadinaDesign;

namespace MaccyPlus.App.Popup;

internal sealed class PopupTitleText : Decorator
{
    private readonly string source;
    private readonly ClipMatchRange[] matches;
    private readonly HighlightMatch highlight;
    private readonly Dictionary<double, (string Text, List<ClipMatchRange> Matches)> cuts = [];
    private (double Dpi, TextFormattingMode Mode) metrics;
    private double lastWidth = double.NaN;

    internal TextBlock Words { get; }

    internal PopupTitleText(string title, IEnumerable<ClipMatchRange> matches, HighlightMatch highlight)
    {
        // Keep the search offsets when replacing line breaks from older or edited titles.
        source = title.IndexOfAny(['\r', '\n', '\v', '\f', '\u0085', '\u2028', '\u2029']) < 0 ? title :
            string.Create(title.Length, title, (result, text) =>
            {
                for (var i = 0; i < result.Length; i++)
                    result[i] = text[i] is '\r' or '\n' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029' ? ' ' : text[i];
            });
        this.matches = matches.Where(r => r.Start >= 0 && r.Length > 0 && r.Start <= source.Length - r.Length)
            .OrderBy(r => r.Start).ToArray();
        this.highlight = highlight;
        Words = new TextBlock
        {
            FontFamily = PDFont.Meta.Family, FontSize = PDFont.Meta.Size, FontWeight = PDFont.Meta.Weight,
            FlowDirection = PD.Direction(source), TextAlignment = TextAlignment.Left, HorizontalAlignment = HorizontalAlignment.Left,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.None,
        };
        VerticalAlignment = VerticalAlignment.Center;
        ClipToBounds = true;
        Child = Words;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var current = (VisualTreeHelper.GetDpi(this).PixelsPerDip, TextOptions.GetTextFormattingMode(this));
        if (metrics != current)
        {
            metrics = current;
            cuts.Clear();
            lastWidth = double.NaN;
        }

        var width = availableSize.Width;
        if (width != lastWidth)
        {
            if (!cuts.TryGetValue(width, out var cut))
            {
                if (cuts.Count == 4) cuts.Clear();
                var parts = PopupTitle.Fit(source, matches.Length > 0 ? matches[0] : null, Fits);
                cuts[width] = cut = Display(parts);
            }
            lastWidth = width;
            Words.Text = cut.Text;
            PopupView.HighlightWords(Words, cut.Text, cut.Matches, highlight);
        }
        return base.MeasureOverride(availableSize);

        bool Fits(Range?[] parts)
        {
            if (double.IsPositiveInfinity(width)) return true;
            var (text, hits) = Display(parts);
            var font = new Typeface(Words.FontFamily, Words.FontStyle, Words.FontWeight, Words.FontStretch);
            var line = new FormattedText(text, Words.Language.GetSpecificCulture(), Words.FlowDirection,
                font, Words.FontSize, Brushes.Black, null, metrics.Mode, metrics.Dpi);
            foreach (var hit in hits)
            {
                if (highlight == HighlightMatch.Bold) line.SetFontWeight(FontWeights.Bold, hit.Start, hit.Length);
                if (highlight == HighlightMatch.Italic) line.SetFontStyle(FontStyles.Italic, hit.Start, hit.Length);
            }
            return line.WidthIncludingTrailingWhitespace <= Math.Max(0, width - 1);
        }
    }

    private (string Text, List<ClipMatchRange> Matches) Display(IEnumerable<Range?> parts)
    {
        var text = new StringBuilder();
        var hits = new List<ClipMatchRange>();
        foreach (var part in parts)
        {
            if (part is not { } range)
            {
                text.Append('…');
                continue;
            }
            var (start, length) = range.GetOffsetAndLength(source.Length);
            foreach (var hit in matches)
            {
                var begin = Math.Max(start, hit.Start);
                var end = Math.Min(start + length, hit.Start + hit.Length);
                if (begin < end) hits.Add(hit with { Start = text.Length + begin - start, Length = end - begin });
            }
            text.Append(source, start, length);
        }
        return (text.ToString(), hits);
    }
}
