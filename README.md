# MaccyPlus for Windows

MaccyPlus keeps a searchable clipboard history for Windows. It remembers text, pictures and copied files. Pin items you use often, give a clip a label or note, and find it again by typing. Rules can open a copied link, look up a ticket, tidy a terminal command or send a clip to your phone.

This is the Windows version of [MaccyPlus for Mac](https://github.com/roypadina/maccyplus), an independent fork of [Maccy](https://github.com/p0deje/Maccy). It is not affiliated with or endorsed by Maccy or its author. The Windows setup targets Windows 11 on x64-compatible PCs.

## Install

Download [**MaccyPlus-Setup.exe**](https://github.com/roypadina/MaccyPlus-Windows/releases/latest/download/MaccyPlus-Setup.exe) and run it. What is new is in the [release notes](https://github.com/roypadina/MaccyPlus-Windows/releases/latest).
Setup installs for your Windows account and needs no administrator rights.

This is a beta and the setup file is not signed yet. Windows may show “Windows protected your PC”. If you trust the
download, choose **More info**, then **Run anyway**. Smart App Control can block the app completely. The SHA-256 of the
file is in the release notes, and the source code is public. To check the download, run this in PowerShell and compare:

```powershell
(Get-FileHash "$HOME\Downloads\MaccyPlus-Setup.exe").Hash.ToLower()
```

To remove MaccyPlus, go to **Windows Settings → Apps → Installed apps → MaccyPlus → Uninstall**. The uninstaller asks whether to delete your history and settings too.

## Clipboard history

Click the MaccyPlus tray icon by the clock, or press **Win+Alt+C**. If the icon is hidden, look under the small arrow in the taskbar corner. Right-click it for Settings, updates and the seven-page **MaccyPlus Guide**.

| Keys | What they do with the default settings |
| --- | --- |
| Win+Alt+C | Open the history from any app |
| Type, then Up or Down | Search and choose an item |
| Enter, click, or Ctrl+1 through Ctrl+9 | Copy the chosen item |
| Alt+Enter or Alt+click | Paste into the app you were using |
| Alt+Shift+Enter or Alt+Shift+click | Paste as plain text when text is available |
| Ctrl+Space | Show or hide the preview |
| Alt+P | Pin or unpin the chosen item |
| Alt+Backspace | Delete the chosen item |
| Ctrl+Alt+Backspace | Clear unpinned items |
| Ctrl+Alt+Shift+Backspace | Clear all items, including pins |
| Ctrl+Alt+1 through Ctrl+Alt+9 | Run the numbered action on the chosen item |
| Alt+click the tray icon | Pause or resume recording |
| Alt+Shift+click the tray icon | Skip the next copy when recording is on |

Settings lets you change the shortcuts and choose whether Enter copies or pastes. If Windows refuses to paste into a window running as administrator, paste there yourself.

## Updating

In **Settings › General › Updates**, choose **When it is out**, **Once a week** or **Never** for the pop-up. A new version always shows in Settings and the tray menu, and the update window shows the changes of every version you missed. Drag the update pop-up to move it, or choose **Later** for a reminder.

## Actions and rules

In **Settings › Actions**, give a rule one or more conditions and an ordered list of actions. Match all or any conditions, such as a URL, an email address, a file path, a text pattern or the app that copied it. The first action is the default. The Actions list shows actions for the selected history item. Global action shortcuts work on the latest copy, and a rule can run its default action when you copy a matching value.

Actions include opening a URL or a local file, opening in an app, web search, Reveal in Explorer, text transforms and Send to ntfy. A terminal condition uses the list of terminal apps in Settings. A PowerShell action needs approval on this PC and receives the copied text on standard input.

### Send to ntfy

Add **Send to ntfy** to a rule and enter your topic. Leave **Server** blank to use ntfy.sh, or enter your own server. Set a title or tags if you want. For a protected topic, use a username and password, or leave the username blank and put the access token in the password field.

Text becomes the message. Pictures go as PNG attachments. When you send copied files yourself, each file becomes a separate attachment. A shortcut or click can send a file. Automatic sends work with text and pictures and skip recent echoes from ntfy.

## Command line

The installed console tool is `maccyplus`. MaccyPlus adds its folder to your PATH at its first start, so new terminals find it by name, and takes it out when you uninstall. The file is `%LOCALAPPDATA%\Programs\MaccyPlus\bin\maccyplus.exe`. In PowerShell:

```powershell
$bin = "$env:LOCALAPPDATA\Programs\MaccyPlus\bin\maccyplus.exe"
& $bin rules describe
& $bin rules list
& $bin terminals list
& $bin plugins list
& $bin folders list
& $bin settings list
& $bin settings set historySize 300
& $bin settings set searchMode fuzzy
& $bin history add --text 'SELECT 1;' --label orders-debug --note 'Test database'
& $bin history list --label orders-debug
```

`rules describe` prints the available conditions and actions and the shortcut syntax. Use `rules export` to save a rules array and `rules import --file <path>` to replace the rules. Automatic Open in app actions need local approval in Settings. You can run them manually.

`settings list` prints the available keys and their current values. Use `settings get <key>` to read one, `settings set <key> <value>` to change it, and `settings reset <key>` to restore its default. Values use JSON. Plain text such as `fuzzy` is treated as a string. Window size and position are managed by the app. Setting `ignoreOnlyNextEvent` to `true` also enables `ignoreEvents`. Setting `ignoreEvents` to `false` clears both.

After saving changes, the tool asks the running app to reload. If the app does not acknowledge the reload, the command prints a warning to stderr and exits successfully. `history` needs the app running. It can add, list, get, update, pin, unpin, move to the top, copy or delete clips. `history add` leaves the live clipboard as it was unless you pass `--copy`.

## Plugins

**Settings › Plugins** lists bundled plugins and lets you manage marketplace packages and local folders. A plugin folder has a `plugin.json` manifest. Declarative plugins use JSON predicates or text transforms. JavaScript plugins run in an isolated Windows AppContainer. Use `folders add <path>` to register a local folder and `plugins enable <id>` or `plugins disable <id>` to toggle a package. The [MaccyPlus Plugins repository](https://github.com/roypadina/MaccyPlus-Plugins) describes the manifest format and the official marketplace.

## Files and privacy

MaccyPlus keeps its data under `%LOCALAPPDATA%\MaccyPlus`.

| File or folder | What it holds |
| --- | --- |
| `history\` | Clip contents, titles, labels, notes, source app and other history metadata. Windows DPAPI encrypts the data for the current Windows user. Damaged clips are set aside under `history\damaged\`. |
| `settings.json` and `settings.json.bak` | Settings and their last readable copy, including ignore lists and patterns. |
| `rules.json` and `command-approvals.dat` | Rules in JSON, with ntfy secrets encrypted for this Windows user and tied to their server and username. PowerShell approvals are separately encrypted. |
| `plugins\` and `plugin-state.json` | Installed packages, source settings and permissions. |
| `kit.json`, `Updates\` and `report-draft.json` | Guide, update and usage preferences, downloaded updates and the unsent report draft. Draft text is stored as JSON on this PC. |
| `logs\` | Local diagnostics. |

Copies marked `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory = 0` or `Clipboard Viewer Ignore` are skipped before reading their contents. A copy with `CanUploadToCloudClipboard = 0` can stay in local history. It skips automatic actions and keeps the mark when picked. Settings also lets you ignore apps, patterns and clipboard formats.

History stays on this PC. When an action sends a clip to ntfy, the configured server receives the message or attachment, plus any title and tags you set. Web Search and Open as URL pass the applicable query or address to your browser. Marketplace and update checks contact their configured endpoints.

**Anonymous usage data** is available in builds configured with a feedback endpoint. It is on by default unless disabled in setup or Settings. After a 24-hour wait, the app can send one report per day with a random installation ID, date, app and Windows version, architecture, language, installation age, settings choices, grouped settings counts and which of my other apps are installed. It also includes counts such as launches, history picks and actions run. It has no clip contents, configured names, programs you use or ignore, keys, patterns, server addresses or topics. Turn it off in Welcome or Settings › General to delete the ID and pending counts. The app shows the last accepted report in Settings.

**Reports and requests** contain what you enter, how long the form was open and, if you leave the details checked, the app and Windows details shown in the form. The configured relay turns a submitted report into a public GitHub issue. Builds without a relay open GitHub in your browser. Closing the form keeps your unsent draft.

## Differences from the Mac

- Windows uses a tray icon, Windows clipboard privacy marks, Windows OCR where available and per-user DPAPI storage. The Windows interface is in English.
- Windows source-app rules use executable names such as `msedge.exe`. Common Mac bundle IDs are translated. Terminal bundle IDs match the configured terminal list.
- Reveal in Finder becomes Reveal in Explorer. macOS Shortcuts are unavailable on Windows. Use an approved PowerShell action for local scripts.
- Windows listens for clipboard changes. There is no clipboard polling interval, tray icon style picker or in-app switch to hide the tray icon. The usage snapshot omits the corresponding Mac keys `checkInterval`, `menuIcon` and `showInStatusBar`.
- Encrypted history and saved credentials are local to the Windows user. Re-enter ntfy secrets when importing rules with credentials saved on a Mac.

## Build and test

Check out the submodules and use the .NET 10 SDK. On Windows:

```powershell
git submodule update --init --recursive
dotnet build MaccyPlus.sln
dotnet test tests/MaccyPlus.Core.Tests --no-build
dotnet test tests/MaccyPlus.App.Tests --no-build
dotnet run --project tools/Pictures --no-build -- pictures
```

The Core tests also run on macOS. See [Contributing](CONTRIBUTING.md) for the project layout and [the Windows test plan](docs/TESTPLAN.md) for the PC checks.

## Support

[Support the project on Ko-fi](https://ko-fi.com/roypadina).

## License

[MIT](LICENSE). Based on [Maccy](https://github.com/p0deje/Maccy) by Alex Rodionov. MIT.
