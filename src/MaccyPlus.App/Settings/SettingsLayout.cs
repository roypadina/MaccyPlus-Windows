using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PadinaDesign;
using static PadinaDesign.PD;

namespace MaccyPlus.App.Settings;

internal sealed partial class SettingsPages
{
    private static TextBlock Words(string text, PDFont font, string color = PDColor.Ink)
    {
        var words = Text(text, font, color, wrap: true);
        words.TextTrimming = TextTrimming.None;
        return words;
    }

    private static Border Divider() =>
        new Border { Height = 1, SnapsToDevicePixels = true }.Color(Border.BackgroundProperty, PDColor.Stroke);

    private static Border InsetRows(IEnumerable<UIElement> rows, double indent = 16, bool leadingDivider = false)
    {
        var stack = V(0);
        foreach (var row in rows)
        {
            if (leadingDivider || stack.Children.Count > 0) stack.Children.Add(Divider());
            stack.Children.Add(row);
        }
        return new Border { Child = stack, Margin = new Thickness(indent, 0, 16, 0) };
    }

    private static FrameworkElement CompactRow(string title, FrameworkElement control)
    {
        var label = Words(title, PDFont.BodyStrong).Margin(0, 0, 10);
        var row = Fill(label, right: control).Margin(16, 4, 16, 4);
        row.Background = Brushes.Transparent;
        row.MinHeight = 26;
        return row;
    }

    private static CheckBox Check(string name, bool on, Action<bool> change)
    {
        var box = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center }.Named(name);
        box.SetResourceReference(FrameworkElement.StyleProperty, "PD.Switch");
        box.Checked += (_, _) => change(true);
        box.Unchecked += (_, _) => change(false);
        return box;
    }

    private static FrameworkElement ToggleRow(string title, CheckBox box)
    {
        var row = CompactRow(title, box);
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!e.Handled && box.IsEnabled) box.IsChecked = box.IsChecked != true;
        };
        return row;
    }

    private static ComboBox Choice<T>(string name, IEnumerable<(T Value, string Words)> choices, T selected, Action<T> change)
    {
        var box = new ComboBox { VerticalAlignment = VerticalAlignment.Center }.Named(name);
        foreach (var (value, words) in choices)
        {
            var item = new ComboBoxItem { Content = words, Tag = value };
            box.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, selected)) box.SelectedItem = item;
        }
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem { Tag: T value }) change(value);
        };
        PassWheelOn(box, () => !box.IsDropDownOpen);
        return box;
    }

    private static void PassWheelOn(UIElement element, Func<bool> when) => element.PreviewMouseWheel += (_, e) =>
    {
        if (!when()) return;
        e.Handled = true;
        (VisualTreeHelper.GetParent(element) as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            { RoutedEvent = UIElement.MouseWheelEvent });
    };

    private static TextBox Entry(string name, string text, string hint, Action<string> change)
    {
        var box = new TextBox { Text = text, FlowDirection = Direction(text) }.Named(name, hint);
        PDHint.SetText(box, hint);
        box.TextChanged += (_, _) =>
        {
            box.FlowDirection = Direction(box.Text);
            change(box.Text);
        };
        return box;
    }

    private static FrameworkElement EditorField(string title, FrameworkElement field, double width, UIElement? button = null)
    {
        var label = Words(title, PDFont.BodyStrong).Margin(0, 0, 12);
        var value = Fill(field, right: button);
        Grid.SetColumn(value, 1);
        return new Grid
        {
            Margin = new Thickness(0, 2, 0, 2),
            ColumnDefinitions = { new(), new() { Width = new GridLength(2, GridUnitType.Star), MaxWidth = width } },
            Children = { label, value },
        };
    }

    private static PDButton Trash(string name, Action remove) => PDButton.OnlyIcon(PDGlyph.Delete, name, remove);

    private static DockPanel Sheet(string title, string description, UIElement body, UIElement[] buttons,
        FrameworkElement? leading = null, UIElement? sign = null, bool wash = false, bool scroll = false)
    {
        var words = V(4, Words(title, PDFont.Headline).Heading(1),
            description.Length == 0 ? null : Words(description, PDFont.Body, PDColor.SecondaryInk));
        var header = new Border
        {
            Child = Fill(words, left: sign is null ? null : new Border { Child = sign }.Margin(0, 0, 12)),
            Padding = new Thickness(24, 9, 24, 10),
        }.Color(Border.BackgroundProperty, wash ? PDColor.Hero : PDColor.Window);
        var foot = new Border
        {
            Child = Fill(leading ?? new Border(), right: H(8, buttons)),
            Padding = new Thickness(24, 12, 24, 14),
        };
        if (scroll)
        {
            foot.BorderThickness = new Thickness(0, 1, 0, 0);
            foot.SetResourceReference(Border.BorderBrushProperty, PDColor.Stroke);
        }
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        var content = new Border { Child = body, Padding = new Thickness(24, 10, 24, 3) };
        var sheet = new DockPanel { Children = { header, foot } }.Color(Panel.BackgroundProperty, PDColor.Window);
        sheet.Children.Add(scroll ? new ScrollViewer
        {
            Content = content, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        } : content);
        return sheet;
    }

    private static FrameworkElement ProblemLine(string text) => ProblemLine(text, out _);

    private static FrameworkElement ProblemLine(string text, out TextBlock words)
    {
        words = Words(text, PDFont.SmallStrong, PDColor.RoleInk(PDRole.Fix));
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Polite);
        return Fill(words, left: Icon(PDGlyph.Warning, 12, PDColor.RoleInk(PDRole.Fix)).Margin(0, 0, 6));
    }

    private static Ellipse Dot(bool filled) => new Ellipse
    {
        Width = 9, Height = 9, StrokeThickness = 1, VerticalAlignment = VerticalAlignment.Center,
        Fill = Brushes.Transparent,
    }.Color(filled ? Shape.FillProperty : Shape.StrokeProperty, filled ? PDColor.Accent : PDColor.SecondaryInk);
}
