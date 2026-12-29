---
name: maccyplus
description: >-
  Configure MaccyPlus for Windows from Git Bash or PowerShell. Use for
  clipboard rules, actions, global shortcuts, app settings, terminal apps, plugins, or
  clipboard history. Start with the live provider catalog before editing rules.
---

# MaccyPlus for Windows

## Find the CLI

Run `bin\maccyplus.exe` from the MaccyPlus installation. The default location is
`%LOCALAPPDATA%\Programs\MaccyPlus\bin\maccyplus.exe`. Use the installed
program's folder or the unpacked release folder for a custom location.

**PowerShell 7.3 or later**

```powershell
$install = Get-ItemPropertyValue -ErrorAction SilentlyContinue -Name InstallLocation -Path (
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{11223B4F-1C65-48B2-B149-7ED42B3D0C70}_is1'
)
if (!$install) { $install = Join-Path $env:LOCALAPPDATA 'Programs\MaccyPlus' }
$maccy = Join-Path $install 'bin\maccyplus.exe'
if (!(Test-Path -LiteralPath $maccy -PathType Leaf)) { throw 'Find bin\maccyplus.exe in the MaccyPlus installation.' }
$OutputEncoding = [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
& $maccy --version
& $maccy rules describe
```

**Git Bash**

```bash
bin="$(cygpath -u "$LOCALAPPDATA")/Programs/MaccyPlus/bin/maccyplus.exe"
test -f "$bin" || { printf '%s\n' 'Set bin to the installed bin/maccyplus.exe.' >&2; }
maccy() { MSYS2_ARG_CONV_EXCL='*' "$bin" "$@"; }
maccy --version
maccy rules describe
```

The Git Bash wrapper keeps MSYS from interpreting parts of a text or JSON
argument as paths. Pass Windows paths to `--file` and `folders`. For example,
`maccy rules import --file "$(cygpath -aw ./sample-rules.json)"`. In PowerShell,
use the default native argument passing in 7.3 and newer and the call operator
`&`. Prefer stdin or `--file` for multiline JSON. Quote each path and text
argument. Use a UTF-8 pipe or a file for data coming from a shell with legacy
argument quoting.

## Commands

Use `rules describe` to get the installed condition and action providers,
parameter names and kinds, value kinds, match modes, and shortcut grammar.
`--help` lists command groups and `history --help` lists history options.

| Group | Verbs |
| --- | --- |
| `rules` | `list`, `export`, `get <id>`, `add <input>`, `update <id> <input>`, `remove <id>`, `move <id> <index>`, `enable <id>`, `disable <id>`, `import <input>`, `describe` |
| `terminals` | `list`, `add <program.exe>`, `remove <program.exe>`, `reset` |
| `plugins` | `list`, `enable <package-id>`, `disable <package-id>` |
| `folders` | `list`, `add <path>`, `remove <path>` |
| `settings` | `list`, `get <key>`, `set <key> <value>`, `reset <key>` |
| `history` | `list [--limit N] [--label L] [--search Q] [--pinned] [--full]`, `get <id>`, `add [--text T or stdin] [--label L] [--note N] [--pin] [--copy]`, `update <id> [--label L] [--note N]`, `pin <id>`, `unpin <id>`, `top <id>`, `copy <id>`, `delete <id>` |

Pass rule JSON with `--json '<json>'`, `--file <path>`, or redirected stdin.
`add` and `update` take one rule object. `update` replaces the rule under
the supplied ID. Fetch it with `get` before editing. `import` replaces the
entire rule set with an array. Use `rules export` to save a snapshot. `move`
uses zero-based indices. The CLI asks the running app to reload after an edit.
A missing acknowledgement prints a warning to stderr and keeps exit code `0`.
Rules, terminals, plugins, folders, and settings also work while the app is closed. History
requires the running app in the current Windows session. The Settings Plugins
page handles remote marketplace installation and removal.

Commands print UTF-8 JSON to stdout and errors to stderr. Successful
`rules remove` has empty stdout. Exit codes are `0` for success, `1` for
errors, and `2` when the history app is unreachable. Read IDs from parsed
JSON and pass the uppercase strings through unchanged. `plugins list` returns
`packages`, `disabled`, `localFolders`, and `marketplaces`. Each package has
`id`, `name`, and `providers`. Each provider has `id`, `name`, `kind`,
and `engine`. The package list shows active providers. Enable and disable
return the updated list of disabled package IDs.

`settings list` returns the supported `settings.json` keys and values. Use
`settings get historySize`, `settings set historySize 300`, or
`settings reset historySize`. Use JSON for types such as booleans, numbers,
arrays, and null. Plain text such as `fuzzy` is treated as a string. An
unknown key, invalid value, or out-of-range number exits with code `1`.
The app manages window size and position. Set `ignoreOnlyNextEvent` to
`true` to pause for one copy, or set `ignoreEvents` to `false` to clear
both pause settings.

History items have `id`, `index`, `kind` (`text`, `image`, or `file`),
`title`, `text`, `label`, `note`, `pin`, `app`, `copies`,
`firstCopiedAt`, and `lastCopiedAt`. The index is the zero-based position
in the unfiltered history. Missing labels, notes, pin keys, and source apps use
JSON `null`. Dates are UTC ISO 8601 to the second. `list` defaults to 20
items and previews at most 500 characters per item. Use `--full` or `get`
for full text. `--label` finds substrings in labels. `--search` finds
substrings in text, labels, and notes. `history update` clears a label or
note with an empty string and preserves an omitted field. `delete` returns
`{"deleted":"<id>"}`. `history add` preserves stdin line endings, including
the final newline supplied by a here-doc. Use `printf '%s'` in Git Bash
when the text should end without a newline.

## Rule JSON and Windows behavior

Rules have `schemaVersion` (3), `id`, `name`, `enabled`, `matchMode`
(`all` or `any`), `conditions`, `actions`, and `autoRunDefault`. Rule
and action IDs are generated when omitted. Each condition has an `id`,
`provider`, and `params` object. Each action has a `provider`, a `params`
object, and an optional `shortcut`. Use the provider IDs from `describe`.
For example, use `builtin.kind` with `{"kind":"text"}`, `builtin.regex` with
`{"pattern":"^DEMO-"}`, or `builtin.sourceApp` with
`{"bundleID":"Code.exe"}`. Empty conditions never match.

The first action is the rule's default. Order rules by priority. A
per-action shortcut runs that action on the current clipboard, independent
of the conditions. The global default-action shortcut uses the first
matching rule. Use modifiers joined by `+`, as in `Win+Ctrl+Alt+Shift+X`.
The parser accepts any modifier order. Imported `cmd` means Win and `opt` means Alt. The latest copy must
be eligible for the requested action. If recording was paused or the
latest copy was ignored, the shortcut sends nothing.

- Use program names such as `Code.exe` in the terminal list and in the
  `bundleID` parameter for `builtin.sourceApp` and `builtin.openInApp`.
  Common Mac bundle IDs are mapped to their Windows equivalents.
  Ask the user to approve the target in Settings before using Open in app
  automatically. Manual runs work without that approval.
- `builtin.revealInFinder` reveals a path in Explorer. `builtin.openFile`
  reveals executable programs and scripts and opens other files with their
  default programs.
- Use `builtin.runCommand` with `{"script":"…"}` for PowerShell. The copied
  text goes to the script on stdin. Ask the user to review and save the
  action in Settings to approve it on this PC. Adding or importing a script
  leaves it pending approval. Apple Shortcuts actions remain in imported
  rules and are unavailable on Windows.
- For `builtin.ntfy`, leave `server` blank for ntfy.sh. Enter a password or
  token in the app's Settings for a protected topic. An access token uses
  the password field with no username. Windows stores the password as a
  `dpapi:` reference tied to the Windows user, PC, server, and username.
  Mac `keychain:` references and unresolvable Windows references require
  re-entry in Settings. Keep real credentials out of arguments, scripts,
  and transcripts.

## 1. Send to ntfy with a shortcut

Replace the invented server and topic with the destination the user chose.
Set the action's shortcut to an available combination. Leave
`autoRunDefault` false to send on demand.

**Git Bash**

```bash
maccy rules add <<'JSON'
{
  "name": "Send sample to ntfy",
  "conditions": [{"id":"468BFC90-5A7E-4270-9523-CD6E579D39F0","provider":"builtin.kind","params":{"kind":"text"}}],
  "actions": [{
    "provider": "builtin.ntfy",
    "params": {"server":"https://notify.example.com","topic":"sample-inbox"},
    "shortcut": "ctrl+shift+f9"
  }],
  "autoRunDefault": false
}
JSON
```

**PowerShell**

```powershell
@'
{
  "name": "Send sample to ntfy",
  "conditions": [{"id":"468BFC90-5A7E-4270-9523-CD6E579D39F0","provider":"builtin.kind","params":{"kind":"text"}}],
  "actions": [{
    "provider": "builtin.ntfy",
    "params": {"server":"https://notify.example.com","topic":"sample-inbox"},
    "shortcut": "ctrl+shift+f9"
  }],
  "autoRunDefault": false
}
'@ | & $maccy rules add
```

With MaccyPlus running, copy an invented sample such as `Sample delivery`
and press Ctrl+Shift+F9. The same shortcut can send a copied file or image.

## 2. Change one action's shortcut

```powershell
$id = '01234567-89AB-CDEF-8012-3456789ABCDE' # Replace with the returned rule ID.
$rule = & $maccy rules get $id | ConvertFrom-Json -AsHashtable
if ($LASTEXITCODE -ne 0) { throw 'Could not read the rule.' }
$rule.actions[0]['shortcut'] = 'ctrl+shift+f10'
$rule | ConvertTo-Json -Depth 50 -Compress | & $maccy rules update $id
```

## 3. Register a terminal or a local plugin

```bash
maccy terminals add WindowsTerminal.exe
maccy terminals list
maccy folders add 'C:\Users\sam\sample-plugins'
maccy plugins list
maccy plugins disable com.example.sample
```

A local plugin package has a `plugin.json` manifest and any JavaScript
entry files it declares. Follow the installed catalog for available provider
types. Settings handles permissions and consent.

## 4. Add and find a history entry

```bash
printf '%s' 'Sample line: "שלום" ^ 100% 🌿' | maccy history add --label 'Samples' --note 'For the demo' --pin
maccy history list --label Samples --search demo --pinned --limit 5
```
