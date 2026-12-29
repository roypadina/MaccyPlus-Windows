# Contributing to MaccyPlus for Windows

Bug reports, feature ideas, documentation and code are welcome. Keep changes focused and follow the [Code of Conduct](CODE_OF_CONDUCT.md). This repo is public. Use invented clips, account names, paths, topics and credentials in tests, pictures and reports.

## Build and test

Use Windows 11 and the .NET 10 SDK for the full suite.

```powershell
git clone --recurse-submodules https://github.com/roypadina/MaccyPlus-Windows.git
cd MaccyPlus-Windows
dotnet build MaccyPlus.sln
dotnet test tests/MaccyPlus.Core.Tests --no-build
dotnet test tests/MaccyPlus.App.Tests --no-build
dotnet run --project tools/Pictures --no-build -- pictures welcome about guide-0-history --scale 1.5
```

Pictures save light and dark PNGs to the folder you name. Leave out the names to save every view. Core tests run on macOS as well. WPF tests and pictures run on Windows. Use [the PC test plan](docs/TESTPLAN.md) for the tray, clipboard, paste and setup checks.

To build a local setup on Windows with PowerShell 7.2 or later:

```powershell
./publish.ps1 -Out ./out/program
./external/PadinaDesignSystem/windows/Setup/build-setup.ps1 -Script ./setup.iss -Source ./out/program -Out ./out/setup
```

The **Test build** workflow makes a setup artifact for PC testing. Use a throwaway signing key and test endpoints when testing updates and feedback.

## Layout

- `src/MaccyPlus.Core` holds settings, history, rules, plugin logic and the command protocol.
- `src/MaccyPlus.App` holds WPF windows, the tray, clipboard, shortcuts and paste.
- `src/MaccyPlus.Tool` builds the console tool that setup installs under `bin\`.
- `tests/MaccyPlus.Core.Tests` covers platform-independent behavior. `tests/MaccyPlus.App.Tests` covers Windows integration. `tools/Pictures` draws views with invented data.
- `external/maccyplus` pins the Mac app. `external/PadinaDesignSystem` provides the Windows controls, app kit and shared setup.

When a change affects both apps, follow [AGENTS.md](AGENTS.md) and record the maintainer's decision in [MAC-CHANGES.md](MAC-CHANGES.md) before advancing the Mac pin. Update the guide, README and changelog when the change affects them.

## Report a problem or suggest a change

Check the open issues for an existing report. Include the app version, Windows version, steps with made-up data, what you expected and what happened. For larger changes, discuss the scope in an issue before opening a pull request. [Issues](https://github.com/roypadina/MaccyPlus-Windows/issues)
