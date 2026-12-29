using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaccyPlus.Core;
using PadinaDesign;
using static PadinaDesign.PD;

namespace MaccyPlus.App.Settings;

internal sealed partial class SettingsPages
{
    private readonly Dictionary<Guid, CommandDraft> commandDrafts = [];
    private Guid? selectedRule;
    private PDList? ruleList;
    private Border? ruleDetail;
    private bool writingRules;

    private UIElement Actions()
    {
        shortcuts.Clear();
        var list = new PDList("Rules", id =>
        {
            selectedRule = Guid.Parse(id);
            ShowRule(fromTop: true);
        }, "Add Rule", AddRule, "Remove Rule", id =>
        {
            var key = Guid.Parse(id);
            if (!UpdateRules(rules => rules.RemoveAll(rule => rule.Id == key))) return;
            selectedRule = null;
            UpdateRuleList();
            ShowRule(fromTop: true);
        }, moved: MoveRule)
        {
            Margin = new Thickness(20, 4, 0, 18),
        };
        ruleList = list;
        var detail = ruleDetail = new Border();
        var tools = new PDFlow(6,
            Small("Terminal apps…", () => ShowSheet("Terminal apps", 480, TerminalAppsSheet)),
            Small("Restore Presets", RestorePresets, "Add the built-in rules that are missing"));
        var left = Fill(list, bottom: new PDBlock(tools).Margin(20, 0, 0, 8));
        var body = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(220) }, new ColumnDefinition() },
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() },
            Children = { left, detail },
        };
        Grid.SetRowSpan(left, 2);
        Grid.SetRowSpan(detail, 2);
        Grid.SetColumn(detail, 1);
        body.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 610;
            body.ColumnDefinitions[0].Width = new GridLength(narrow ? 0 : 220);
            Grid.SetColumn(left, narrow ? 1 : 0);
            Grid.SetRowSpan(left, narrow ? 1 : 2);
            Grid.SetRow(detail, narrow ? 1 : 0);
            Grid.SetRowSpan(detail, narrow ? 1 : 2);
            left.MaxHeight = narrow ? 170 : double.PositiveInfinity;
            list.Margin = new Thickness(20, 4, narrow ? 20 : 0, 2);
        };
        body.Unloaded += (_, _) =>
        {
            if (ReferenceEquals(ruleList, list)) ruleList = null;
            if (ReferenceEquals(ruleDetail, detail)) ruleDetail = null;
        };
        UpdateRuleList();
        ShowRule(fromTop: true);
        return body;
    }

    private void UpdateRuleList()
    {
        if (ruleList is null) return;
        ruleList.Set(model.Rules.Rules.Select(rule => new PDListItem(rule.Id.ToString(),
            string.IsNullOrWhiteSpace(rule.Name) ? "New rule" : rule.Name, Glyph: rule.Enabled ? "●" : "○", Off: !rule.Enabled, Said: true)),
            selectedRule?.ToString());
    }

    private void AddRule()
    {
        var rule = new ActionRule { Conditions = [NewCondition()], Actions = [NewAction()] };
        if (!UpdateRules(rules => rules.Add(rule))) return;
        selectedRule = rule.Id;
        UpdateRuleList();
        ShowRule(fromTop: true);
    }

    private void MoveRule(string id, int index) => UpdateRules(rules =>
    {
        var old = rules.FindIndex(rule => rule.Id == Guid.Parse(id));
        if (old < 0) return;
        var rule = rules[old];
        rules.RemoveAt(old);
        rules.Insert(Math.Clamp(index, 0, rules.Count), rule);
    });

    private void RestorePresets() => UpdateRules(rules =>
        rules.AddRange(RuleStore.Presets().Where(preset => rules.All(rule => !rule.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase)))));

    private void ShowRule(bool fromTop = false)
    {
        if (ruleDetail is null) return;
        shortcuts.Clear();
        var offset = !fromTop && ruleDetail.Child is PDPane old ? old.VerticalOffset : 0;
        var rule = model.Rules.Rules.FirstOrDefault(rule => rule.Id == selectedRule);
        var pane = rule is null ? null : RuleEditor(rule);
        ruleDetail.Child = pane ?? (UIElement)new PDEmpty("Select a rule, or add one.",
            model.Rules.Problem ?? "Actions run on clipboard values that match a rule, from the popup's right-click menu, a global shortcut, or automatically on copy.",
            "\uE945", PDRole.News);
        if (offset > 0) pane?.ScrollToVerticalOffset(offset);
    }

    private PDPane RuleEditor(ActionRule rule)
    {
        var conditions = new List<UIElement?>
        {
            new PDPicker<MatchMode>("Match mode", [(MatchMode.All, "Match ALL conditions"), (MatchMode.Any, "Match ANY condition")],
                rule.MatchMode, value => EditRule(rule.Id, latest => latest with { MatchMode = value })),
        };
        conditions.AddRange(rule.Conditions.SelectMany(condition => ConditionRows(rule.Id, condition)));
        conditions.Add(Buttons(Small("Add Condition", () => EditAndShow(rule.Id,
            latest => latest with { Conditions = [.. latest.Conditions, NewCondition()] }), glyph: PDGlyph.Add)));

        var actions = new List<UIElement?>();
        if (rule.Actions.Count == 0) actions.Add(new PDNothing("No actions yet."));
        for (var i = 0; i < rule.Actions.Count; i++) actions.AddRange(ActionRows(rule.Id, rule.Actions[i], i == 0));
        actions.Add(Buttons(Small("Add Action", () => EditAndShow(rule.Id,
            latest => latest with { Actions = [.. latest.Actions, NewAction()] }), glyph: PDGlyph.Add)));

        return new(
            new PDGroup("",
                new PDField("Rule name", rule.Name, value => EditRule(rule.Id, latest => latest with { Name = value }), width: 220),
                new PDToggle("Enabled", rule.Enabled, on => EditRule(rule.Id, latest => latest with { Enabled = on }))),
            new PDGroup("Conditions", [.. conditions]),
            new PDGroup("Actions", "The top action is the default.", null, [.. actions]),
            new PDGroup("", new PDToggle("Run automatically", rule.AutoRunDefault,
                on => EditRule(rule.Id, latest => latest with { AutoRunDefault = on }),
                "Run the default action automatically when a matching value is copied.")),
            new PDGroup("", DefaultShortcut()));
    }

    private IEnumerable<UIElement> ConditionRows(Guid ruleId, RuleCondition condition)
    {
        var options = Providers(ProviderKind.Condition).ToArray();
        var descriptor = options.FirstOrDefault(d => d.Id == condition.Provider);
        yield return ProviderPicker("Condition", condition.Provider, options, value => EditAndShow(ruleId,
            rule => rule with { Conditions = [.. rule.Conditions.Select(c => c.Id == condition.Id && c.Provider == condition.Provider
                ? c with { Provider = value, Params = [] } : c)] }));
        foreach (var field in Fields(descriptor, condition.Params, (key, value) => EditRule(ruleId, rule => rule with
        {
            Conditions = [.. rule.Conditions.Select(c => c.Id == condition.Id && c.Provider == condition.Provider
                ? c with { Params = WithParam(c.Params, key, value) } : c)],
        }))) yield return field;
        yield return Buttons(ProviderInfo(descriptor),
            Small("Remove Condition", () => EditAndShow(ruleId, latest => latest with
            {
                Conditions = [.. latest.Conditions.Where(c => c.Id != condition.Id)],
            }), glyph: PDGlyph.Remove));
    }

    private IEnumerable<UIElement> ActionRows(Guid ruleId, ActionConfig action, bool isDefault)
    {
        var options = Providers(ProviderKind.Action).ToArray();
        var descriptor = options.FirstOrDefault(d => d.Id == action.Provider);
        yield return ProviderPicker("Action", action.Provider, options, value =>
        {
            if (EditAction(ruleId, action, latest => latest with { Provider = value, Params = [] }))
            {
                commandDrafts.Remove(action.Id);
                ShowRule();
            }
        });
        foreach (var field in Fields(descriptor, action.Params,
                     (key, value) => EditAction(ruleId, action, latest => latest with { Params = WithParam(latest.Params, key, value) })))
            yield return field;
        if (action.Provider == "builtin.ntfy") yield return Password(ruleId, action);
        if (action.Provider == BuiltinProviders.RunCommandId) yield return Command(ruleId, action);
        yield return Shortcut("Shortcut", action.Shortcut,
            value => EditAction(ruleId, action, latest => latest with { Shortcut = value }), new(HotkeyPurpose.RuleAction, action.Id),
            "Runs this action on the current clip, regardless of rules.");
        yield return Buttons(ProviderInfo(descriptor),
            isDefault ? new PDPill("Default", "\uE735", PDRole.News) :
                Small("Make Default", () => EditAndShow(ruleId, rule => rule with
                {
                    Actions = [.. rule.Actions.Where(a => a.Id == action.Id), .. rule.Actions.Where(a => a.Id != action.Id)],
                }), glyph: "\uE734"),
            Small("Remove Action", () =>
            {
                if (EditRule(ruleId, rule => rule with { Actions = [.. rule.Actions.Where(a => a.Id != action.Id)] }))
                {
                    commandDrafts.Remove(action.Id);
                    ShowRule();
                }
            }, glyph: PDGlyph.Remove));
    }

    private IEnumerable<ProviderDescriptor> Providers(ProviderKind kind) =>
        (kind == ProviderKind.Action
            ? model.Registry.Actions.Select(item => item.Descriptor)
            : model.Registry.Conditions.Select(item => item.Descriptor)).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase);

    private PDLine ProviderPicker(string title, string provider, IReadOnlyList<ProviderDescriptor> options, Action<string> changed)
    {
        var values = options.Where(BuiltinProviders.ShowInPicker).Select(item => (item.Id, item.Name)).ToList();
        var known = values.Any(item => item.Id == provider);
        if (!known) values.Add((provider, options.FirstOrDefault(item => item.Id == provider)?.Name ?? provider));
        var row = new PDPicker<string>(title, values, provider, changed);
        row.Box.MaxWidth = 225;
        if (!known) row.Problem = provider == BuiltinProviders.RunShortcutId
            ? "Apple Shortcuts is unavailable on Windows." : "This provider is unavailable. Its parameters are kept.";
        return row;
    }

    private UIElement? ProviderInfo(ProviderDescriptor? descriptor) => descriptor?.LongHelp is { Length: > 0 } help
        ? PDButton.OnlyIcon(PDGlyph.Info, $"About {descriptor.Name}", () => PDWindow.Tell(owner, descriptor.Name, help)) : null;

    private IEnumerable<UIElement> Fields(ProviderDescriptor? descriptor, JsonObject parameters, Action<string, string?> set)
    {
        var specs = descriptor?.Params ?? [];
        foreach (var spec in specs)
        {
            var value = Parameter(parameters, spec.Key);
            switch (spec.Kind)
            {
                case ParamKind.Text:
                case ParamKind.BundleId:
                    if (spec.Kind == ParamKind.BundleId)
                    {
                        var field = new PDField(spec.Label, value, text => set(spec.Key, text), spec.Placeholder ?? "", width: 190);
                        var choose = Small("Choose…", () => ChooseProgram(program => field.Box.Text = program,
                            allowAppId: descriptor?.Id == "builtin.openInApp"), "Choose a program").Named($"Choose {spec.Label}");
                        yield return field;
                        yield return Buttons(choose);
                    }
                    else yield return new PDField(spec.Label, value, text => set(spec.Key, text), spec.Placeholder ?? "", width: 220);
                    break;
                case ParamKind.ValueKind:
                    yield return ParamPicker(spec, value, Enum.GetValues<ValueKind>().Select(kind => (ValueClassifier.Key(kind), kind switch
                    {
                        ValueKind.Url => "URL", ValueKind.Email => "Email", ValueKind.Phone => "Phone number",
                        ValueKind.FilePath => "File path", ValueKind.ColorHex => "Hex color", _ => kind.ToString(),
                    })), set);
                    break;
                case ParamKind.PathType:
                    yield return ParamPicker(spec, value, [("file", "File"), ("folder", "Folder")], set);
                    break;
                case ParamKind.Secret when descriptor?.Id != "builtin.ntfy":
                    yield return new PDLine(spec.Label, value.Length > 0 ? "Stored secret" : "No secret set");
                    break;
                case ParamKind.Command when descriptor?.Id != BuiltinProviders.RunCommandId:
                    yield return new PDLine(spec.Label, value);
                    break;
            }
        }
        foreach (var (key, value) in parameters)
        {
            if (specs.Any(spec => spec.Key == key)) continue;
            var words = key.Equals("password", StringComparison.OrdinalIgnoreCase) ||
                value is JsonValue text && text.TryGetValue<string>(out var raw) && Secrets.IsReference(raw)
                ? "Stored secret" : value?.ToJsonString() ?? "null";
            yield return new PDLine(key, words);
        }
    }

    private static PDLine ParamPicker(ParamSpec spec, string value, IEnumerable<(string Value, string Words)> options, Action<string, string?> set)
    {
        var items = options.ToList();
        if (value.Length == 0) value = spec.Placeholder ?? items[0].Value;
        if (items.All(item => item.Value != value)) items.Add((value, value));
        return new PDPicker<string>(spec.Label, items, value, next => set(spec.Key, next));
    }

    private PDBlock Password(Guid ruleId, ActionConfig action)
    {
        var stored = Parameter(action.Params, "password").Length > 0;
        var secret = new PDSecret("Password", _ => { }, stored ? "Leave blank to keep" : "Password or token (optional)", width: 220);
        PDButton save = null!, remove = null!;
        save = Small("Save Password", Save);
        remove = Small("Remove", () =>
        {
            if (!EditAction(ruleId, action, latest => latest with { Params = WithParam(latest.Params, "password", null) })) return;
            SetStored(false);
        }).Named("Remove stored password");
        secret.Box.PasswordChanged += (_, _) =>
        {
            using var secretValue = secret.Box.SecurePassword;
            save.IsEnabled = secretValue.Length > 0;
        };
        secret.Box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Save();
        };
        secret.Box.LostKeyboardFocus += (_, _) =>
        {
            // A click on Remove discards the input as well as the stored secret.
            if (!remove.IsMouseOver) Save();
        };
        SetStored(stored);
        return new PDBlock(V(4, secret, new PDFlow(6, save, remove)));

        void Save()
        {
            var typed = secret.Box.Password;
            if (typed.Length == 0) return;
            if (!EditAction(ruleId, action, latest => latest with
            {
                Params = WithParam(latest.Params, "password",
                    model.Secrets.Protect(typed, Parameter(latest.Params, "server"), Parameter(latest.Params, "username"))),
            })) return;
            SetStored(true);
        }

        void SetStored(bool value)
        {
            secret.Box.Clear();
            PDHint.SetText(secret.Box, value ? "Leave blank to keep" : "Password or token (optional)");
            secret.Box.Named("Password", value ? "Leave blank to keep the stored password." : "Password or token (optional)");
            save.IsEnabled = false;
            remove.IsEnabled = value;
        }
    }

    private PDBlock Command(Guid ruleId, ActionConfig action)
    {
        var saved = Parameter(action.Params, "script");
        if (!commandDrafts.TryGetValue(action.Id, out var draft) || !draft.IsDirty)
            commandDrafts[action.Id] = draft = new(saved);

        PDEditor editor = null!;
        PDButton save = null!, revert = null!, allow = null!;
        editor = new PDEditor("Command", draft.Text, text => { draft.Text = text; Update(); }, height: 105);
        editor.Done = Save;
        save = Small("Save Command", Save, "Save and approve this command (Ctrl+Enter)");
        revert = Small("Revert", () => { commandDrafts.Remove(action.Id); ShowRule(); }, "Discard edits to this command");
        allow = Small("Allow This Command", () =>
        {
            var live = model.Rules.Rules.FirstOrDefault(rule => rule.Id == ruleId)?.Actions.FirstOrDefault(a => a.Id == action.Id);
            if (live?.Provider != action.Provider || Parameter(live.Params, "script") != saved)
            {
                editor.Problem = "This command changed. Open the rule again to review it.";
                return;
            }
            if (Approve(saved)) ShowRule();
        });
        Update();
        return new(V(5, Text("Command", PDFont.BodyStrong), editor, new PDFlow(6, save, revert, allow)));

        void Update()
        {
            var waiting = !draft.IsDirty && saved.Length > 0 && !model.Approvals.IsApproved(action.Id, saved);
            editor.Problem = waiting ? "Review this command before allowing it to run." :
                draft.IsDirty && !draft.CanSave(saved) ? "The saved command changed. Revert to see the latest command." : "";
            allow.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
            save.IsEnabled = draft.CanSave(saved);
            revert.IsEnabled = draft.IsDirty;
        }

        void Save()
        {
            if (!draft.CanSave(saved)) return;
            var script = draft.Text;
            if (!EditAction(ruleId, action, latest =>
            {
                if (!draft.CanSave(Parameter(latest.Params, "script"))) throw new ActionException("This command changed before it could be saved.");
                return latest with { Params = WithParam(latest.Params, "script", script) };
            })) return;
            commandDrafts.Remove(action.Id);
            if (script.Length > 0) Approve(script);
            ShowRule();
        }

        bool Approve(string script) => Try(() => model.Approvals.Approve(action.Id, script), "This command could not be approved.");
    }

    internal FrameworkElement TerminalAppsSheet(Action close)
    {
        var group = new PDGroup("");
        void Refresh()
        {
            var apps = model.Settings.Current.TerminalApps.OfType<string>().ToArray();
            group.Set(apps.Length == 0 ? [new PDNothing("No terminal apps configured.")] : [.. apps.Select(app =>
                new PDLine(app, control: PDButton.OnlyIcon(PDGlyph.Remove, $"Remove {app}", () =>
                {
                    Set(x => x with { TerminalApps = Remove(x.TerminalApps, app) });
                    Refresh();
                })))]);
        }
        Refresh();
        var add = Small("Add…", () => ChooseProgram(app =>
        {
            Set(x => x with { TerminalApps = AddUnique(x.TerminalApps, app) });
            Refresh();
        }), glyph: PDGlyph.Add);
        var reset = Small("Reset to Defaults", () =>
        {
            Set(x => x with { TerminalApps = [.. TerminalApps.Defaults] });
            Refresh();
        });
        return new PDSetupSheet("Terminal apps", "Copies from these apps count as coming from a terminal (the “From terminal” condition).",
            group, [new PDButton("Done", close, "", PDButtonKind.Filled).Default().Cancel()], leading: new PDFlow(6, add, reset));
    }

    private bool UpdateRules(Action<List<ActionRule>> edit)
    {
        writingRules = true;
        try { return Try(() => model.Rules.Update(edit), "Rules could not be saved."); }
        finally { writingRules = false; }
    }

    private void RulesChanged()
    {
        if (commandDrafts.Count > 0)
        {
            var live = model.Rules.Rules.SelectMany(rule => rule.Actions)
                .Where(action => action.Provider == BuiltinProviders.RunCommandId).Select(action => action.Id).ToHashSet();
            foreach (var id in commandDrafts.Keys.Where(id => !live.Contains(id)).ToArray()) commandDrafts.Remove(id);
        }
        UpdateRuleList();
        if (!writingRules) ShowRule();
    }

    private bool EditRule(Guid id, Func<ActionRule, ActionRule> edit) => UpdateRules(rules =>
    {
        var index = rules.FindIndex(rule => rule.Id == id);
        if (index < 0) throw new ActionException("This rule was removed.");
        rules[index] = edit(rules[index]);
    });

    private bool EditAction(Guid ruleId, ActionConfig item, Func<ActionConfig, ActionConfig> edit) => EditRule(ruleId, rule =>
    {
        if (!rule.Actions.Any(a => a.Id == item.Id && a.Provider == item.Provider))
            throw new ActionException("This action changed before it could be saved.");
        return rule with { Actions = [.. rule.Actions.Select(a => a.Id == item.Id ? edit(a) : a)] };
    });

    private void EditAndShow(Guid ruleId, Func<ActionRule, ActionRule> edit)
    {
        if (EditRule(ruleId, edit)) ShowRule();
    }

    private static PDBlock Buttons(params UIElement?[] buttons) => new(new PDFlow(6, buttons));
    private static RuleCondition NewCondition() => new() { Provider = "builtin.kind", Params = new() { ["kind"] = "url" } };
    private static ActionConfig NewAction() => new() { Provider = "builtin.openURL" };
    private static string Parameter(JsonObject p, string key) =>
        p[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private static JsonObject WithParam(JsonObject parameters, string key, string? value)
    {
        var result = (JsonObject)parameters.DeepClone();
        if (value is null) result.Remove(key);
        else result[key] = value;
        return result;
    }
}
