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
    private static readonly Func<UIElement?> EnabledDot = () => Dot(true).Named("Enabled");
    private static readonly Func<UIElement?> DisabledDot = () => Dot(false).Named("Disabled");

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
        }, moved: MoveRule);
        list.Background = System.Windows.Media.Brushes.Transparent;
        ruleList = list;
        var detail = ruleDetail = new Border();
        var terminal = Small("Terminal apps…", () => ShowSheet("Terminal apps", 480, TerminalAppsSheet));
        var presets = Small("Restore Presets", RestorePresets, "Add the built-in rules that are missing");
        terminal.HorizontalAlignment = presets.HorizontalAlignment = HorizontalAlignment.Left;
        var tools = V(4, Divider(), terminal, Divider(), presets).Margin(16, 0, 16, 8);
        var left = Box(Fill(list, bottom: tools), PDColor.Soft, PDRadius.Group).Margin(24, 4, 0, 18);
        var body = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(258) }, new ColumnDefinition() },
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() },
            Children = { left, detail },
        };
        Grid.SetRowSpan(left, 2);
        Grid.SetRowSpan(detail, 2);
        Grid.SetColumn(detail, 1);
        body.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 624;
            body.ColumnDefinitions[0].Width = new GridLength(narrow ? 0 : 258);
            Grid.SetColumn(left, narrow ? 1 : 0);
            Grid.SetRowSpan(left, narrow ? 1 : 2);
            Grid.SetRow(detail, narrow ? 1 : 0);
            Grid.SetRowSpan(detail, narrow ? 1 : 2);
            left.MaxHeight = narrow ? 220 : double.PositiveInfinity;
            left.Margin = new Thickness(24, 4, narrow ? 24 : 0, narrow ? 6 : 18);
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
            string.IsNullOrWhiteSpace(rule.Name) ? "New rule" : rule.Name, Sign: rule.Enabled ? EnabledDot : DisabledDot, Said: true)),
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
            "\uE945", PDRole.News) { VerticalAlignment = VerticalAlignment.Center };
        if (offset > 0) pane?.ScrollToVerticalOffset(offset);
    }

    private PDPane RuleEditor(ActionRule rule)
    {
        var conditions = new List<UIElement?>
        {
            Buttons(new PDSegments<MatchMode>("Match mode", [(MatchMode.All, "Match ALL conditions"), (MatchMode.Any, "Match ANY condition")],
                rule.MatchMode, value => EditRule(rule.Id, latest => latest with { MatchMode = value }))
                { BorderThickness = new Thickness(1) }.Color(Border.BorderBrushProperty, PDColor.Stroke)),
        };
        conditions.AddRange(rule.Conditions.Select(condition => ConditionRow(rule.Id, condition)));
        conditions.Add(Buttons(Small("Add Condition", () => EditAndShow(rule.Id,
            latest => latest with { Conditions = [.. latest.Conditions, NewCondition()] }), glyph: PDGlyph.Add)));

        var actions = new List<UIElement?>();
        if (rule.Actions.Count == 0) actions.Add(new PDNothing("No actions yet."));
        for (var i = 0; i < rule.Actions.Count; i++) actions.Add(ActionRow(rule.Id, rule.Actions[i], i == 0));
        actions.Add(Buttons(Small("Add Action", () => EditAndShow(rule.Id,
            latest => latest with { Actions = [.. latest.Actions, NewAction()] }), glyph: PDGlyph.Add)));

        return new(
            new PDGroup("",
                EditorField("Rule name", Entry("Rule name", rule.Name, "", value => EditRule(rule.Id, latest => latest with { Name = value })),
                    240).Margin(16, 2, 16, 2),
                new PDToggle("Enabled", rule.Enabled, on => EditRule(rule.Id, latest => latest with { Enabled = on }))),
            new PDGroup("Conditions", [.. conditions]),
            new PDGroup("Actions", "The top action is the default.", null, [.. actions]),
            new PDGroup("", new PDToggle("Run automatically", rule.AutoRunDefault,
                on => EditAndShow(rule.Id, latest => latest with { AutoRunDefault = on }),
                "Run the default action automatically when a matching value is copied."), AllowApp(rule)),
            new PDGroup("", DefaultShortcut()));
    }

    private UIElement ConditionRow(Guid ruleId, RuleCondition condition)
    {
        var options = Providers(ProviderKind.Condition).ToArray();
        var descriptor = options.FirstOrDefault(d => d.Id == condition.Provider);
        var header = ProviderHeader("Condition", condition.Provider, descriptor, options, 158,
            value => EditAndShow(ruleId, rule => rule with
            {
                Conditions = [.. rule.Conditions.Select(c => c.Id == condition.Id && c.Provider == condition.Provider
                    ? c with { Provider = value, Params = [] } : c)],
            }),
            Trash("Remove Condition", () => EditAndShow(ruleId, rule => rule with
            {
                Conditions = [.. rule.Conditions.Where(c => c.Id != condition.Id)],
            })));
        var fields = Fields(descriptor, condition.Params, 240, (key, value) => EditRule(ruleId, rule => rule with
        {
            Conditions = [.. rule.Conditions.Select(c => c.Id == condition.Id && c.Provider == condition.Provider
                ? c with { Params = WithParam(c.Params, key, value) } : c)],
        })).ToArray();
        return V(0, header, fields.Length == 0 ? null : InsetRows(fields, indent: 32, leadingDivider: true));
    }

    private UIElement ActionRow(Guid ruleId, ActionConfig action, bool isDefault)
    {
        var options = Providers(ProviderKind.Action).ToArray();
        var descriptor = options.FirstOrDefault(d => d.Id == action.Provider);
        var header = ProviderHeader("Action", action.Provider, descriptor, options, 200, value =>
        {
            if (EditAction(ruleId, action, latest => latest with { Provider = value, Params = [] }))
            {
                commandDrafts.Remove(action.Id);
                ShowRule();
            }
        }, H(6, isDefault ? new PDPill("Default", "\uE735", PDRole.News) :
                Small("Make Default", () => EditAndShow(ruleId, rule => rule with
                {
                    Actions = [.. rule.Actions.Where(a => a.Id == action.Id), .. rule.Actions.Where(a => a.Id != action.Id)],
                })),
            Trash("Remove Action", () =>
            {
                if (EditRule(ruleId, rule => rule with { Actions = [.. rule.Actions.Where(a => a.Id != action.Id)] }))
                {
                    commandDrafts.Remove(action.Id);
                    ShowRule();
                }
            })));

        var fields = Fields(descriptor, action.Params, 300,
            (key, value) =>
            {
                if (EditAction(ruleId, action, latest => latest with { Params = WithParam(latest.Params, key, value) }) &&
                    action.Provider == BuiltinProviders.OpenInAppId && key == "bundleID" && model.ResolveApp(value) is { } target)
                    Approve(action.Id, target); // chosen here by the user
            }).ToList();
        if (action.Provider == BuiltinProviders.NtfyId) fields.Add(Password(ruleId, action));
        if (action.Provider == BuiltinProviders.RunCommandId) fields.Add(Command(ruleId, action).Margin(-16, 0, -16, 0));
        fields.Add(Shortcut("Shortcut", action.Shortcut,
            value => EditAction(ruleId, action, latest => latest with { Shortcut = value }), new(HotkeyPurpose.RuleAction, action.Id),
            "Runs this action on the current clip, regardless of rules.").Margin(-16, 0, -16, 0));
        return V(0, header, InsetRows(fields, indent: 32, leadingDivider: true));
    }

    /// <summary>A rule from a file or the command line starts no program by itself before the user has seen which one.</summary>
    private PDLine? AllowApp(ActionRule rule)
    {
        if (!rule.AutoRunDefault || rule.Actions.FirstOrDefault() is not { Provider: BuiltinProviders.OpenInAppId } action ||
            model.ResolveApp(Parameter(action.Params, "bundleID")) is not { } target ||
            model.Approvals.IsAppApproved(action.Id, target)) return null;
        return new("This rule may not start a program by itself yet", target,
            Small("Allow This App", () => { if (Approve(action.Id, target)) ShowRule(); }));
    }

    private bool Approve(Guid actionId, string app) =>
        Try(() => model.Approvals.ApproveApp(actionId, app), "This app could not be approved.");

    private IEnumerable<ProviderDescriptor> Providers(ProviderKind kind) =>
        (kind == ProviderKind.Action
            ? model.Registry.Actions.Select(item => item.Descriptor)
            : model.Registry.Conditions.Select(item => item.Descriptor))
        .Select(WindowsProviderWords).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase);

    private FrameworkElement ProviderHeader(string title, string provider, ProviderDescriptor? descriptor,
        IReadOnlyList<ProviderDescriptor> options, double width, Action<string> changed, FrameworkElement remove)
    {
        var values = options.Where(BuiltinProviders.ShowInPicker).Select(item => (item.Id, item.Name)).ToList();
        var known = values.Any(item => item.Id == provider);
        if (!known) values.Add((provider, descriptor?.Name ?? provider));
        var picker = Choice(title, values, provider, changed).Tip(descriptor?.Description ?? provider);
        var info = ProviderInfo(descriptor);
        var help = new Border { Child = info, HorizontalAlignment = HorizontalAlignment.Left }.Margin(4);
        Grid.SetColumn(help, 1);
        Grid.SetColumn(remove, 2);
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new() { Width = new GridLength(2, GridUnitType.Star), MaxWidth = width },
                new() { MinWidth = info?.Width + 4 ?? 0 },
                new() { Width = GridLength.Auto },
            },
            Children = { picker, help, remove },
        }.Margin(16, 3, 16, 3);
        if (known) return header;
        var problem = provider == BuiltinProviders.RunShortcutId ? "Apple Shortcuts is unavailable on Windows." :
            "This provider is unavailable. Its parameters are kept.";
        System.Windows.Automation.AutomationProperties.SetItemStatus(picker, problem);
        return V(0, header, ProblemLine(problem).Margin(16, 0, 16, 4));
    }

    private PDButton? ProviderInfo(ProviderDescriptor? descriptor) => descriptor?.LongHelp is { Length: > 0 } help
        ? PDButton.OnlyIcon(PDGlyph.Info, $"About {descriptor.Name}", () => PDWindow.Tell(owner, descriptor.Name, help)) : null;

    private IEnumerable<UIElement> Fields(ProviderDescriptor? descriptor, JsonObject parameters, double width, Action<string, string?> set)
    {
        var specs = descriptor?.Params ?? [];
        foreach (var spec in specs)
        {
            var value = Parameter(parameters, spec.Key);
            switch (spec.Kind)
            {
                case ParamKind.Text:
                case ParamKind.BundleId:
                    var field = Entry(spec.Label, value, spec.Placeholder ?? "", text => set(spec.Key, text));
                    var choose = spec.Kind == ParamKind.BundleId
                        ? Small("Choose…", () => ChooseProgram(program => field.Text = program,
                            allowAppId: descriptor?.Id == "builtin.openInApp"), "Choose a program").Named($"Choose {spec.Label}")
                        : null;
                    yield return EditorField(spec.Label, field, width, choose?.Margin(8));
                    break;
                case ParamKind.ValueKind:
                    yield return ParamPicker(spec, value, Enum.GetValues<ValueKind>().Select(kind => (ValueClassifier.Key(kind), kind switch
                    {
                        ValueKind.Url => "URL", ValueKind.Email => "Email", ValueKind.Phone => "Phone number",
                        ValueKind.FilePath => "File path", ValueKind.ColorHex => "Hex color", _ => kind.ToString(),
                    })), set, width);
                    break;
                case ParamKind.PathType:
                    yield return ParamPicker(spec, value, [("file", "File"), ("folder", "Folder")], set, width);
                    break;
                case ParamKind.Secret when descriptor?.Id != BuiltinProviders.NtfyId:
                    yield return DisplayParam(spec.Label, value.Length > 0 ? "Stored secret" : "No secret set");
                    break;
                case ParamKind.Command when descriptor?.Id != BuiltinProviders.RunCommandId:
                    yield return DisplayParam(spec.Label, value);
                    break;
            }
        }
        foreach (var (key, value) in parameters)
        {
            if (specs.Any(spec => spec.Key == key)) continue;
            var words = key.Equals("password", StringComparison.OrdinalIgnoreCase) ||
                value is JsonValue text && text.TryGetValue<string>(out var raw) && Secrets.IsReference(raw)
                ? "Stored secret" : value?.ToJsonString() ?? "null";
            yield return DisplayParam(key, words);
        }
    }

    private static FrameworkElement DisplayParam(string name, string value) =>
        V(2, Words(name, PDFont.BodyStrong), Words(value, PDFont.Small, PDColor.SecondaryInk)).Margin(0, 5, 0, 5);

    private static FrameworkElement ParamPicker(ParamSpec spec, string value, IEnumerable<(string Value, string Words)> options,
        Action<string, string?> set, double width)
    {
        var items = options.ToList();
        if (value.Length == 0) value = spec.Placeholder ?? items[0].Value;
        if (items.All(item => item.Value != value)) items.Add((value, value));
        return EditorField(spec.Label, Choice(spec.Label, items, value, next => set(spec.Key, next)), width);
    }

    private FrameworkElement Password(Guid ruleId, ActionConfig action)
    {
        var password = new PasswordBox();
        PDButton remove = null!;
        remove = Trash("Remove stored password", () =>
        {
            if (EditAction(ruleId, action, latest => latest with { Params = WithParam(latest.Params, "password", null) }))
                SetStored(false);
        });
        password.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Save();
        };
        password.LostKeyboardFocus += (_, _) =>
        {
            if (!remove.IsMouseOver || Mouse.LeftButton != MouseButtonState.Pressed) Save();
        };
        SetStored(Parameter(action.Params, "password").Length > 0);
        return EditorField("Password", password, 300, remove.Margin(4));

        void Save()
        {
            var typed = password.Password;
            if (typed.Length == 0) return;
            if (EditAction(ruleId, action, latest => latest with
            {
                Params = WithParam(latest.Params, "password",
                    model.Secrets.Protect(typed, Parameter(latest.Params, "server"), Parameter(latest.Params, "username"))),
            })) SetStored(true);
        }

        void SetStored(bool value)
        {
            password.Clear();
            var hint = value ? "Leave blank to keep" : "Password or token (optional)";
            PDHint.SetText(password, hint);
            password.Named("Password", hint);
            remove.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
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
            group.Set(apps.Length == 0 ? new PDNothing("No terminal apps configured.") : InsetRows(apps.Select(app =>
                Fill(Words(app, PDFont.BodyStrong), right: Trash($"Remove {app}", () =>
                {
                    Set(x => x with { TerminalApps = Remove(x.TerminalApps, app) });
                    Refresh();
                })).Margin(0, 2, 0, 2))));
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
        var sheet = Sheet("Terminal apps", "Copies from these apps count as coming from a terminal (the “From terminal” condition).",
            group, [new PDButton("Done", close, "", PDButtonKind.Filled, small: true).Default().Cancel()], new PDFlow(6, add, reset),
            wash: true, scroll: true);
        var factor = owner is SettingsWindow settings ? settings.TextScale : 1;
        var room = owner is null ? 480 : PDScreen.Room(owner).Height;
        sheet.MaxHeight = Math.Clamp(room - 40, 1, 440) / factor;
        return sheet;
    }

    private bool UpdateRules(Action<List<ActionRule>> edit)
    {
        writingRules = true;
        try { return Try(() => model.Rules.Update(edit), "Rules could not be saved."); }
        finally { writingRules = false; }
    }

    private void RulesChanged()
    {
        if (!Pages.Dispatcher.CheckAccess()) { Pages.Dispatcher.BeginInvoke((Action)RulesChanged); return; }
        if (disposed) return;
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

    private static PDBlock Buttons(params UIElement?[] buttons) => new(new PDFlow(6, buttons))
        { Padding = new Thickness(16, 4, 16, 4) };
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
