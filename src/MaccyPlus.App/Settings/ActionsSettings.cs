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
    private Border? appApproval;
    private bool writingRules, refreshAfterRuleSave;
    private static readonly Func<UIElement?> EnabledDot = () => Dot(true).Named("Enabled");
    private static readonly Func<UIElement?> DisabledDot = () => Dot(false).Named("Disabled");

    private UIElement Actions()
    {
        shortcuts.Clear();
        var list = new PDList("Rules", id =>
        {
            if (selectedRule is { } previous) CommitRuleFields(previous);
            selectedRule = Guid.Parse(id);
            ShowRule(fromTop: true);
        }, "Add Rule", AddRule, "Remove Rule", id =>
        {
            var key = Guid.Parse(id);
            if (!CommitRuleFields(key)) return;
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
        if (selectedRule is { } previous) CommitRuleFields(previous);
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
        if (ruleFields.Values.Any(edit => edit.IsSaving))
        {
            refreshAfterRuleSave = true;
            return;
        }
        shortcuts.Clear();
        appApproval = null;
        var offset = !fromTop && ruleDetail.Child is PDPane old ? old.VerticalOffset : 0;
        if (selectedRule is { } id) CommitRuleFields(id);
        var rule = model.Rules.Rules.FirstOrDefault(rule => rule.Id == selectedRule);
        var pane = rule is null ? null : RuleEditor(rule);
        ruleDetail.Child = pane ?? (UIElement)new PDEmpty("Select a rule, or add one.",
            model.Rules.Problem ?? "Actions run on clipboard values that match a rule, from the popup's right-click menu, a global shortcut, or automatically on copy.",
            "\uE945", PDRole.News) { VerticalAlignment = VerticalAlignment.Center };
        if (offset > 0) pane?.ScrollToVerticalOffset(offset);
    }

    private PDPane RuleEditor(ActionRule rule)
    {
        appApproval = new Border();
        UpdateAppApproval();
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

        var name = Entry("Rule name", rule.Name, "");
        Draft(rule.Id, rule.Id, "name", edit => EditRule(rule.Id, latest => latest with { Name = edit.Changes["name"] }))
            .Bind("name", name);

        return new(
            new PDGroup("",
                EditorField("Rule name", name, 240).Margin(16, 2, 16, 2),
                new PDToggle("Enabled", rule.Enabled, on => EditRule(rule.Id, latest => latest with { Enabled = on }))),
            new PDGroup("Conditions", [.. conditions]),
            new PDGroup("Actions", "The top action is the default.", null, [.. actions]),
            new PDGroup("", new PDToggle("Run automatically", rule.AutoRunDefault,
                on => EditAndShow(rule.Id, latest => latest with { AutoRunDefault = on }),
                "Run the default action automatically when a matching value is copied."), appApproval),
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
                    ? c with { Provider = value, Params = PickerDefaults(options, value) } : c)],
            }),
            Trash("Remove Condition", () => EditAndShow(ruleId, rule => rule with
            {
                Conditions = [.. rule.Conditions.Where(c => c.Id != condition.Id)],
            })));
        var fields = Fields(ruleId, condition.Id, descriptor, condition.Params, 240,
            (key, value) => EditRule(ruleId, rule =>
        {
            if (!rule.Conditions.Any(c => c.Id == condition.Id && c.Provider == condition.Provider))
                throw new ActionException("This condition changed before it could be saved.");
            return rule with
            {
                Conditions = [.. rule.Conditions.Select(c => c.Id == condition.Id
                    ? c with { Params = WithParam(c.Params, key, value) } : c)],
            };
        })).ToArray();
        return V(0, header, fields.Length == 0 ? null : InsetRows(fields, indent: 32, leadingDivider: true));
    }

    private UIElement ActionRow(Guid ruleId, ActionConfig action, bool isDefault)
    {
        var options = Providers(ProviderKind.Action).ToArray();
        var descriptor = options.FirstOrDefault(d => d.Id == action.Provider);
        var header = ProviderHeader("Action", action.Provider, descriptor, options, 200, value =>
        {
            if (CommitRuleFields(ruleId) &&
                EditAction(ruleId, action, latest => latest with { Provider = value, Params = PickerDefaults(options, value) }))
            {
                commandDrafts.Remove(action.Id);
            }
            ShowRule();
        }, H(6, isDefault ? new PDPill("Default", "\uE735", PDRole.News) :
                Small("Make Default", () => EditAndShow(ruleId, rule => rule with
                {
                    Actions = [.. rule.Actions.Where(a => a.Id == action.Id), .. rule.Actions.Where(a => a.Id != action.Id)],
                })),
            Trash("Remove Action", () =>
            {
                if (CommitRuleFields(ruleId) &&
                    EditRule(ruleId, rule => rule with { Actions = [.. rule.Actions.Where(a => a.Id != action.Id)] }))
                {
                    commandDrafts.Remove(action.Id);
                    ShowRule();
                }
            })));

        var destination = action.Provider == BuiltinProviders.NtfyId
            ? Draft(ruleId, action.Id, "destination", edit => SaveNtfyDestination(ruleId, action, edit)) : null;
        var fields = Fields(ruleId, action.Id, descriptor, action.Params, 300,
            (key, value) =>
            {
                if (!EditAction(ruleId, action, latest => latest with { Params = WithParam(latest.Params, key, value) })) return false;
                if (action.Provider == BuiltinProviders.OpenInAppId && key == "bundleID") UpdateAppApproval();
                return true;
            }, destination, action.Provider == BuiltinProviders.OpenInAppId ? program =>
            {
                if (model.ResolveApp(program) is { } target) Approve(action.Id, target);
                UpdateAppApproval();
            } : null).ToList();
        if (destination is not null) fields.Add(Password(ruleId, action, destination));
        if (action.Provider == BuiltinProviders.RunCommandId) fields.Add(Command(ruleId, action).Margin(-16, 0, -16, 0));
        fields.Add(Shortcut("Shortcut", action.Shortcut,
            value => EditAction(ruleId, action, latest => latest with { Shortcut = value }), new(HotkeyPurpose.RuleAction, action.Id),
            "Runs this action on the current clip, regardless of rules.").Margin(-16, 0, -16, 0));
        return V(0, header, InsetRows(fields, indent: 32, leadingDivider: true));
    }

    private void UpdateAppApproval()
    {
        if (appApproval is not { } host) return;
        var rule = model.Rules.Rules.FirstOrDefault(rule => rule.Id == selectedRule);
        host.Child = rule is null ? null : AllowApp(rule);
        host.Visibility = host.Child is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A rule from a file or the command line starts no program by itself before the user has seen which one.</summary>
    private PDLine? AllowApp(ActionRule rule)
    {
        if (!rule.AutoRunDefault || rule.Actions.FirstOrDefault() is not { Provider: BuiltinProviders.OpenInAppId } action ||
            model.ResolveApp(Parameter(action.Params, "bundleID")) is not { } target ||
            model.Approvals.IsAppApproved(action.Id, target)) return null;
        return new("This rule may not start a program by itself yet", target,
            Small("Allow This App", () =>
            {
                if (!CommitRuleFields(rule.Id) ||
                    model.Rules.Rules.FirstOrDefault(item => item.Id == rule.Id)?.Actions.FirstOrDefault() is not { } live ||
                    live.Id != action.Id || live.Provider != action.Provider ||
                    model.ResolveApp(Parameter(live.Params, "bundleID")) != target) return;
                if (Approve(action.Id, target)) UpdateAppApproval();
            }));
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

    private IEnumerable<UIElement> Fields(Guid ruleId, Guid itemId, ProviderDescriptor? descriptor, JsonObject parameters,
        double width, Func<string, string, bool> set, RuleFieldEdit? destination = null, Action<string>? approveChosenProgram = null)
    {
        var specs = descriptor?.Params ?? [];
        IEnumerable<ParamSpec> ordered = destination is null ? specs : specs.OrderBy(spec => spec.Key is "server" or "topic" or "username" ? 0 : 1);
        foreach (var spec in ordered)
        {
            var value = Parameter(parameters, spec.Key);
            switch (spec.Kind)
            {
                case ParamKind.Text:
                case ParamKind.BundleId:
                    var edit = destination is not null && spec.Key is "server" or "topic" or "username"
                        ? destination : Draft(ruleId, itemId, spec.Key, draft => set(spec.Key, draft.Changes[spec.Key]));
                    var field = Entry(spec.Label, value, spec.Placeholder ?? "");
                    edit.Bind(spec.Key, field);
                    var choose = spec.Kind == ParamKind.BundleId
                        ? Small("Choose…", () =>
                        {
                            if (!edit.Commit()) return;
                            PickProgram(program =>
                            {
                                if (!set(spec.Key, program)) return;
                                approveChosenProgram?.Invoke(program);
                                ShowRule();
                            }, allowAppId: approveChosenProgram is not null);
                        }, "Choose a program").Named($"Choose {spec.Label}")
                        : null;
                    var row = EditorField(spec.Label, field, width, choose?.Margin(8));
                    yield return ReferenceEquals(edit, destination) && spec.Key == "server" ? edit.PlaceProblemUnder(field, row) : row;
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
        Func<string, string, bool> set, double width)
    {
        var items = options.ToList();
        if (value.Length == 0) value = PickerDefault(spec);
        if (items.All(item => item.Value != value)) items.Add((value, value));
        return EditorField(spec.Label, Choice(spec.Label, items, value, next => set(spec.Key, next)), width);
    }

    private static string PickerDefault(ParamSpec spec) => spec.Placeholder ?? (spec.Kind == ParamKind.PathType ? "file" :
        ValueClassifier.Key(Enum.GetValues<ValueKind>()[0]));

    private static JsonObject PickerDefaults(IEnumerable<ProviderDescriptor> options, string provider)
    {
        var parameters = new JsonObject();
        foreach (var spec in options.First(item => item.Id == provider).Params)
            if (spec.Kind is ParamKind.PathType or ParamKind.ValueKind) parameters[spec.Key] = PickerDefault(spec);
        return parameters;
    }

    internal Action<Action<string>, bool>? ProgramChoice { get; init; }

    private void PickProgram(Action<string> choose, bool allowAppId)
    {
        if (ProgramChoice is { } pick) pick(choose, allowAppId);
        else ChooseProgram(choose, allowAppId);
    }

    private static (string Server, string Topic, string User) Route(JsonObject parameters) =>
        (Parameter(parameters, "server"), Parameter(parameters, "topic"), Parameter(parameters, "username"));

    private ActionConfig? SavedAction(Guid ruleId, ActionConfig action) => model.Rules.Rules
        .FirstOrDefault(rule => rule.Id == ruleId)?.Actions.FirstOrDefault(item => item.Id == action.Id && item.Provider == action.Provider);

    private bool SaveNtfyDestination(Guid ruleId, ActionConfig action, RuleFieldEdit edit)
    {
        if (SavedAction(ruleId, action) is not { } current)
        {
            edit.Show("This action changed before its destination could be saved.");
            return false;
        }
        var saved = Route(current.Params);
        var server = edit.Changes.GetValueOrDefault("server", saved.Server).Trim();
        var topic = edit.Changes.GetValueOrDefault("topic", saved.Topic);
        var user = edit.Changes.GetValueOrDefault("username", saved.User);
        if (edit.Changes.ContainsKey("server") && server.Length > 0 && ServerAddress(server) is null)
        {
            edit.Show("Enter a valid server address starting with http:// or https://.");
            return false;
        }

        if (edit.Changes.ContainsKey("server") && server.Length == 0 && saved.Server.Trim().Length > 0 &&
            !IsPublicServer(saved.Server) && edit.PublicDestination != (saved.Server, topic))
        {
            var destination = string.IsNullOrWhiteSpace(topic) ? "The topic is empty." : $"Topic: {topic.Trim()}";
            if (Confirm("Send to ntfy.sh instead?",
                $"This action will send to the public ntfy.sh server.\n{destination}", "Send to ntfy.sh"))
                edit.PublicDestination = (saved.Server, topic);
            else
            {
                server = saved.Server;
                edit.Restore("server", server);
                if (edit.Changes.Count == 0) return true;
            }
        }

        if (edit.Changes.ContainsKey("server")) edit.Changes["server"] = server;
        var password = edit.Changes.GetValueOrDefault("password", "");
        if (!EditAction(ruleId, action, latest =>
        {
            if (Route(latest.Params) != saved) throw new ActionException("The destination changed. Review it and try again.");
            var parameters = (JsonObject)latest.Params.DeepClone();
            foreach (var (name, value) in edit.Changes)
                parameters[name] = name == "password" ? model.Secrets.Protect(password, server, user) : value;
            return latest with { Params = parameters };
        })) return false;
        if (password.Length > 0) edit.Changes["password"] = "";
        return true;
    }

    private static Uri? ServerAddress(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        uri.IsWellFormedOriginalString() && uri.Host.Length > 0 && uri.UserInfo.Length == 0 ? uri : null;

    private static bool IsPublicServer(string server)
    {
        server = server.Trim();
        if (!server.Contains("://", StringComparison.Ordinal)) server = "https://" + server;
        return ServerAddress(server) is { } uri &&
            uri.IsDefaultPort && uri.AbsolutePath.TrimEnd('/').Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
            uri.IdnHost.TrimEnd('.').Equals("ntfy.sh", StringComparison.OrdinalIgnoreCase);
    }

    private FrameworkElement Password(Guid ruleId, ActionConfig action, RuleFieldEdit edit)
    {
        var password = new PasswordBox();
        PDButton remove = null!;
        remove = Trash("Remove stored password", () =>
        {
            password.Clear();
            if (edit.Commit() && EditAction(ruleId, action, latest => latest with { Params = WithParam(latest.Params, "password", null) }))
                SetStored(false);
        });
        SetStored(Parameter(action.Params, "password").Length > 0);
        edit.Bind("password", password, "", value =>
        {
            password.Password = value;
            SetStored(Parameter(SavedAction(ruleId, action)?.Params ?? action.Params, "password").Length > 0);
        });
        password.PasswordChanged += (_, _) => edit.Stage("password", password.Password);
        return EditorField("Password", password, 300, remove.Margin(4));

        void SetStored(bool value)
        {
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
        if (CommitRuleFields(ruleId)) EditRule(ruleId, edit);
        ShowRule();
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
