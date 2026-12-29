using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaccyPlus.Core;
using PadinaDesign;

namespace MaccyPlus.App;

internal static class ItemEditorWindow
{
    private static PDWindow? window;
    private static Editor? editor;

    public static string? BusyWith => editor?.Dirty == true ? "a clip has unsaved edits" : null;

    public static void Show(AppModel model, Clip clip)
    {
        if (window is { } existing)
        {
            existing.Bring();
            return;
        }

        var form = new Editor(model, clip, () => window?.Close());
        var dialog = new PDWindow("Edit Clip", form, 540)
        {
            ShowInTaskbar = false,
        };
        editor = form;
        window = dialog;
        dialog.Loaded += (_, _) => form.FocusTitle();
        dialog.Closed += (_, _) => (window, editor) = (null, null);
        dialog.Show();
        dialog.Bring();
    }

    internal static FrameworkElement Picture(AppModel model, Clip clip) => new Editor(model, clip, () => { }, picture: true);

    private sealed class Editor : DockPanel
    {
        private const int MaxEditableParagraphBytes = 10_000;
        private readonly AppModel model;
        private readonly Clip clip;
        private readonly Action close;
        private readonly TextBox title, label, note, content;
        private readonly ComboBox? key;
        private readonly PDButton done;
        private readonly TextBlock validation = PD.Text("", PDFont.Small, PDColor.RoleInk(PDRole.Fix), wrap: true);
        private readonly TextBlock contentWarning = PD.Text("", PDFont.Small, PDColor.RoleInk(PDRole.Fix), wrap: true);
        private readonly bool richText;
        private readonly string originalTitle, originalLabel, originalNote;
        private readonly string? originalKey;
        private string originalContent = "";
        private bool contentTooLarge;

        internal Editor(AppModel model, Clip clip, Action close, bool picture = false)
        {
            (this.model, this.clip, this.close) = (model, clip, close);
            (originalTitle, originalLabel, originalNote, originalKey) = (clip.Title, clip.Label ?? "", clip.Note ?? "", clip.Pin);
            title = Field("Title", originalTitle);
            title.IsReadOnly = clip.Content(ClipFormat.Image) is not null;
            label = Field("Label", originalLabel);
            note = Field("Note", originalNote, multiline: true);
            note.Height = 55;
            Margin = new Thickness(16);
            LastChildFill = true;
            var fields = PD.V(8, Labeled("Title", title));
            if (clip.IsPinned)
            {
                var pins = model.History.AvailablePins.Append(clip.Pin ?? "").Distinct().Order(StringComparer.Ordinal);
                key = new ComboBox { HorizontalAlignment = HorizontalAlignment.Left, Width = 100 }.Named("Key");
                foreach (var pin in pins) key.Items.Add(new ComboBoxItem { Content = pin.Length == 0 ? "None" : pin, Tag = pin });
                key.SelectedItem = key.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, clip.Pin));
                fields.Children.Add(Labeled("Key", key));
            }
            fields.Children.Add(Labeled("Label", label));
            fields.Children.Add(Labeled("Note", note));
            SetDock(fields, Dock.Top);
            Children.Add(fields);

            done = new PDButton("Done", Save, "Save changes (Ctrl+Enter)", PDButtonKind.Filled) { IsEnabled = false };
            var buttons = PD.H(8, new PDButton("Cancel", close, "Discard changes (Escape)"), done);
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            var bottom = PD.V(4, validation, buttons).Margin(0, 8);
            SetDock(bottom, Dock.Bottom);
            Children.Add(bottom);

            var isText = clip.Content(ClipFormat.Image) is null && clip.Content(ClipFormat.Files) is null &&
                clip.Contents.Any(c => c.Format is ClipFormat.Text or ClipFormat.Rtf or ClipFormat.Html);
            richText = isText && clip.Contents.Any(c => c.Format is ClipFormat.Rtf or ClipFormat.Html);
            content = Field("Content", isText ? "" : "This clip contains no editable text.", multiline: true);
            content.IsReadOnly = true;
            content.Height = 180;
            content.Color(Control.BackgroundProperty, PDColor.Surface);
            var heading = PD.H(8, PD.Text("Content", PDFont.BodyStrong).Heading(2), contentWarning);
            Children.Add(PD.V(6, heading, content).Margin(0, 12));
            if (isText)
            {
                var contents = clip.Contents;
                if (picture) LoadContent(EditorPreview(contents));
                else Loaded += async (_, _) =>
                {
                    var preview = await Task.Run(() => EditorPreview(contents));
                    if (IsLoaded) LoadContent(preview);
                };
            }

            title.TextChanged += (_, _) => Update();
            label.TextChanged += (_, _) => Update();
            note.TextChanged += (_, _) => Update();
            content.TextChanged += (_, _) => Update();
            if (key is not null) key.SelectionChanged += (_, _) => Update();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; close(); }
                else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Save(); }
            };
        }

        private string? SelectedKey => (key?.SelectedItem as ComboBoxItem)?.Tag as string ?? originalKey;

        private bool ContentChanged => !content.IsReadOnly && content.Text != originalContent;

        internal bool Dirty => title.Text != originalTitle || label.Text != originalLabel || note.Text != originalNote ||
            SelectedKey != originalKey || ContentChanged;

        private void LoadContent((string Text, bool Truncated) preview)
        {
            contentTooLarge = preview.Truncated;
            content.Text = preview.Text;
            originalContent = content.Text;
            content.IsReadOnly = preview.Truncated;
            Update();
        }

        private static (string Text, bool Truncated) EditorPreview(IReadOnlyList<ClipContent> contents)
        {
            var preview = ClipText.Preview(contents);
            var offset = 0;
            var bytes = 0;
            foreach (var rune in preview.Text.EnumerateRunes())
            {
                bytes = rune.Value is '\r' or '\n' or '\v' or '\f' or 0x85 or 0x2028 or 0x2029
                    ? 0 : bytes + rune.Utf8SequenceLength;
                if (bytes > MaxEditableParagraphBytes) return (preview.Text[..offset], true);
                offset += rune.Utf16SequenceLength;
            }
            return preview;
        }

        internal void FocusTitle()
        {
            if (title.IsReadOnly && key is not null) key.Focus();
            else
            {
                var focus = title.IsReadOnly ? label : title;
                focus.Focus();
                focus.SelectAll();
            }
        }

        private void Update()
        {
            validation.Text = "";
            contentWarning.Text = contentTooLarge ? "This text is too long to edit." :
                richText && ContentChanged ? "Editing will discard all formatting." : "";
            done.IsEnabled = Dirty;
        }

        private void Save()
        {
            if (!Dirty) return;
            if (model.History.Find(clip.Id) is not { } current)
            {
                validation.Text = "This clip has been removed from history.";
                return;
            }

            var newLabel = label.Text.Trim();
            if (label.Text != originalLabel && (new StringInfo(newLabel).LengthInTextElements > 60 ||
                newLabel.AsSpan().IndexOfAny("\r\n\v\f\u0085\u2028\u2029") >= 0))
            {
                validation.Text = "Use one line and up to 60 characters for the label.";
                label.Focus();
                return;
            }
            var pin = SelectedKey != originalKey ? SelectedKey : current.Pin;
            if (pin != current.Pin && pin is { Length: > 0 } && !model.History.AvailablePins.Contains(pin))
            {
                validation.Text = "That pin key is already in use.";
                key?.Focus();
                return;
            }
            if (!model.History.UpdateClip(current.Id, title.Text != originalTitle ? title.Text : current.Title,
                label.Text != originalLabel ? newLabel : current.Label, note.Text != originalNote ? note.Text : current.Note,
                pin, ContentChanged ? content.Text : null))
            {
                validation.Text = "The clip could not be saved.";
                return;
            }
            close();
        }

        private static TextBox Field(string name, string text, bool multiline = false)
        {
            var field = new TextBox
            {
                Text = text, AcceptsReturn = multiline, MinHeight = 26, Padding = new Thickness(6, 3, 6, 3),
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
                FlowDirection = PD.Direction(text),
            }.Named(name);
            field.TextChanged += (_, _) => field.FlowDirection = PD.Direction(field.Text);
            return field;
        }

        private static FrameworkElement Labeled(string name, FrameworkElement field)
        {
            var words = PD.Text(name, PDFont.Meta);
            words.Width = 86;
            return PD.Fill(field, left: words);
        }
    }
}
