using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace MaccyPlus.App.Settings;

internal sealed partial class SettingsPages
{
    private readonly record struct RuleFieldKey(Guid Rule, Guid Item, string Group);
    private readonly Dictionary<RuleFieldKey, RuleFieldEdit> ruleFields = [];
    private FrameworkElement? focusedRuleField;

    private RuleFieldEdit Draft(Guid rule, Guid item, string group, Func<RuleFieldEdit, bool> save)
    {
        var key = new RuleFieldKey(rule, item, group);
        var edit = new RuleFieldEdit(this, key, save);
        if (ruleFields.TryGetValue(key, out var previous))
        {
            foreach (var (name, value) in previous.Changes) edit.Changes[name] = value;
            edit.Problem = previous.Problem;
            edit.PublicDestination = previous.PublicDestination;
            ruleFields[key] = edit;
        }
        return edit;
    }

    private bool CommitRuleFields(Guid? rule = null)
    {
        var saved = true;
        foreach (var edit in ruleFields.Where(pair => rule is null || pair.Key.Rule == rule).Select(pair => pair.Value).ToArray())
            saved = edit.Commit() && saved;
        return saved;
    }

    private sealed class RuleFieldEdit(SettingsPages page, RuleFieldKey key, Func<RuleFieldEdit, bool> save)
    {
        private readonly Dictionary<string, string> originals = [];
        private readonly Dictionary<string, (FrameworkElement Control, Action<string> Write)> fields = [];
        private bool applying, saving;

        public Dictionary<string, string> Changes { get; } = [];
        public string Problem { get; set; } = "";
        public (string Server, string Topic)? PublicDestination { get; set; }
        public bool IsSaving => saving;
        private Action<string>? showProblem;

        public void Bind(string name, TextBox box)
        {
            Bind(name, box, box.Text, value => box.Text = value);
            box.TextChanged += (_, _) => Stage(name, box.Text);
        }

        public void Bind(string name, FrameworkElement box, string saved, Action<string> write)
        {
            originals[name] = saved;
            fields[name] = (box, write);
            if (Changes.TryGetValue(name, out var draft)) write(draft);
            box.GotKeyboardFocus += (_, _) => page.focusedRuleField = box;
            box.LostKeyboardFocus += (_, e) =>
            {
                if (ReferenceEquals(page.focusedRuleField, box)) page.focusedRuleField = null;
                if (fields.Values.All(field => !ReferenceEquals(field.Control, e.NewFocus))) Commit();
            };
            box.Unloaded += (_, _) =>
            {
                if (ReferenceEquals(page.focusedRuleField, box)) page.focusedRuleField = null;
            };
            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                Commit();
            };
        }

        public void Stage(string name, string value)
        {
            if (applying || page.ruleFields.TryGetValue(key, out var current) && !ReferenceEquals(current, this)) return;
            if (value == originals[name]) Changes.Remove(name);
            else Changes[name] = value;
            if (Changes.Count == 0) page.ruleFields.Remove(key);
            else page.ruleFields[key] = this;
            PublicDestination = null;
            Show("");
        }

        public bool Commit()
        {
            if (!page.ruleFields.TryGetValue(key, out var current) || !ReferenceEquals(current, this)) return true;
            if (saving) return false;
            saving = true;
            try
            {
                if (!save(this)) return false;
                applying = true;
                foreach (var (name, value) in Changes)
                {
                    originals[name] = value;
                    fields[name].Write(value);
                }
                Changes.Clear();
                page.ruleFields.Remove(key);
                PublicDestination = null;
                Show("");
                return true;
            }
            finally
            {
                (applying, saving) = (false, false);
                if (page.refreshAfterRuleSave)
                {
                    page.refreshAfterRuleSave = false;
                    page.Pages.Dispatcher.BeginInvoke(() => { if (!page.disposed) page.ShowRule(); });
                }
            }
        }

        public void Restore(string name, string value)
        {
            originals[name] = value;
            Changes.Remove(name);
            applying = true;
            fields[name].Write(value);
            applying = false;
        }

        public void Show(string problem)
        {
            Problem = problem;
            showProblem?.Invoke(problem);
        }

        public FrameworkElement PlaceProblemUnder(TextBox field, FrameworkElement row)
        {
            var line = ProblemLine(Problem, out var words);
            showProblem = problem =>
            {
                words.Text = problem;
                line.Visibility = problem.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                AutomationProperties.SetItemStatus(field, problem);
            };
            showProblem(Problem);
            return PadinaDesign.PD.V(0, row, line);
        }
    }
}
