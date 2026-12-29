# Windows test plan

Use a disposable Windows 11 profile and invented data. Build with .NET 10 and the submodules checked out.

```powershell
dotnet build MaccyPlus.sln
dotnet test tests/MaccyPlus.Core.Tests --no-build
dotnet test tests/MaccyPlus.App.Tests --no-build
dotnet run --project tools/Pictures --no-build -- pictures
```

CI enables the English (United States) OCR capability before running the unpackaged OCR test. Match the test profile's preferred languages to an installed OCR language when running it locally. Microsoft documents package identity as a requirement for the OCR API. The test exercises the actual unpackaged configuration. [Windows.Media.Ocr documentation](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr)

## Clipboard and paste

- Copy plain text, formatted text from a browser, a transparent PNG, a bitmap, and several files from Explorer. Check that the copied formats paste in applications that accept them. For the transparent picture, also use a destination that accepts the DIB fallback.
- Use a clipboard fixture that publishes each privacy mark, including a missing or unreadable DWORD for an advertised mark, and records format requests. Verify that ignored changes request zero values. Verify that a cloud-opt-out copy stays available locally without automatic actions and carries the opt-out mark when picked.
- Hold the clipboard open in a fixture, then let it go and copy again. The tray remains responsive and sees the new copy. Repeat with delayed rendering that changes the clipboard sequence during the read.
- Open the popup over a text editor with more than one control. Pick a clip and check that it pastes into the original control. Repeat with Alt held, with the editor closed before selection, and with a text editor running as administrator. When pasting is refused, use the original clipboard clip manually.
- Replace the clipboard after choosing a clip but before the paste key is sent. The replacement stays intact. Start a paste stack and check that a physical Ctrl+V and Shift+Insert each advance it once. A held shortcut and the app's injected paste should each leave advancement to the corresponding single action.
- Register distinct shortcuts, then give two entries the same shortcut and give one entry a shortcut owned by another app. Check each registration result. On an AltGr layout, check the warning on a Ctrl+Alt combination that types a letter.

## Actions and placement

- Pick a program by display name and by executable path. Open an invented local text file and an example.com URL. Try a Store app that handles the file or scheme and verify that it receives the activation.
- Run Open file on an invented executable, script and shortcut. Explorer should reveal each. Use an invented network path in an automatic rule and verify that the rule refuses the path before a network access.
- Run an approved command with non-ASCII text and clipboard text that looks like PowerShell. Verify that the script receives the exact text on standard input. Exercise a script that starts a child and waits past the limit, and confirm that both processes exit.
- Check cursor, tray icon, window center, screen center, and last position on a pair of displays at different scale settings. Use a secondary screen left of the primary and move the taskbar. Unplug the secondary screen and reopen a popup last placed there.

## Setup and startup

- Build the test setup with the Test build workflow. Install as a normal user, and verify the Start menu entry, installed icon, app version, and the single console tool at `bin\maccyplus.exe`.
- Start with `--background`, then `--open`. Verify the same process handles the second invocation. Click a toast when the app is already running and when it is closed. Verify that `--quit` exits the running instance and succeeds when no instance exists.
- Exercise the shared kit's signed-feed update and rollback workflow. Verify that `--install-update` reaches the primary process and that an update handoff preserves `settings.json`. Run the CLI immediately before and after an update.
- Uninstall once while keeping data, then reinstall and uninstall with data removal. Check sign-in registration, notification registration, and plugin AppContainer cleanup. Verify that `--cleanup` refuses to run while another copy is active.
