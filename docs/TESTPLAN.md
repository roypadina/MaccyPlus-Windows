# Windows 11 test plan

Use a disposable Windows profile, the .NET 10 SDK and the repo with its submodules. Use only invented clips, accounts and paths. For ntfy, use a test server and a disposable topic such as `sam-notes-48`. Copy the current clipboard into a suitable scratch document or folder before starting so you can restore it at the end.

```powershell
dotnet build MaccyPlus.sln
dotnet test tests/MaccyPlus.Core.Tests --no-build
dotnet test tests/MaccyPlus.App.Tests --no-build
dotnet run --project tools/Pictures --no-build -- pictures
```

The checks below use Windows itself for tray behavior, clipboard formats, focus, account encryption, system integration and layout.

## Setup, Welcome and Guide

1. Install the **Test build** artifact as a regular user. Check the Start menu entry, tray icon and version in **About MaccyPlus**. In PowerShell, run `& "$env:LOCALAPPDATA\Programs\MaccyPlus\bin\maccyplus.exe" rules describe`. Expect the rule catalog as JSON.
2. In Welcome, turn on **Start with Windows**. In **Windows Settings › Apps › Startup**, verify the entry is on. Switch it off there, open Welcome from About, and confirm it shows the Windows Startup message. Turn it back on from Windows Settings and sign out and back in. Expect one tray icon and no window on a background launch.
3. Move the icon under the taskbar arrow. Reopen Welcome from About and follow its directions to find the icon and open history. Use **MaccyPlus Guide**, step through all seven pages with the keyboard and finish. Check that the menu keeps the tour and has no **What's New** entry in the first release.
4. At 100% and 150% display scale, open history, Settings, About, Welcome and the Guide in light and dark mode. Check for clipped controls, legible shortcuts and visible keyboard focus. Try Narrator on the Guide, including the description of each picture.

## Clipboard, shortcuts and paste

1. In Notepad, copy `Meeting notes for Thursday`, `ABC-123` and `https://example.com/docs`. Open history with **Win+Alt+C** and search for `notes`. Pick it with Enter and paste into Notepad. Repeat with Alt+Enter and confirm it pastes into the original control.
2. Copy formatted text from a browser, a transparent PNG from Paint and two scratch files from Explorer. Paste each into an app that accepts that format. For the PNG, try a destination that accepts the bitmap fallback. Paste the rich text with Alt+Shift+Enter and check it arrives as plain text.
3. In Paint create a picture containing `SAM 482` and copy it. With an English OCR language available, check whether the history title appears once OCR completes. Delete the clip before another OCR result can arrive and check it stays deleted. The unpackaged OCR test in CI exercises this configuration. [Windows.Media.Ocr](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr)
4. Use the clipboard fixture to publish each privacy mark, including a missing or unreadable value for a published privacy mark. Check that a skipped copy makes zero requests for clip data. With the cloud opt-out mark, check the clip remains local, automatic rules do not run, and picking it puts back the marker.
5. Hold the clipboard open in the fixture, then release it and copy again. The tray stays responsive and records the next copy. Repeat with delayed rendering that changes the clipboard sequence during a read.
6. Open history over Notepad, close the destination before picking, then repeat with an elevated Notepad. Check that no other window receives the paste and that an unchanged selected clip can be pasted by hand. In a separate run, replace the clipboard before the paste is sent and confirm the replacement survives.
7. In history, start a paste stack with two invented clips. Paste with Ctrl+V and Shift+Insert and check that each physical paste advances once. Pin a clip with Alt+P and clear with Ctrl+Alt+Backspace. Confirm the pin remains.
8. Give two actions the same shortcut, then give one a shortcut already used by another program. Check the conflict message. With an AltGr keyboard layout, record a Ctrl+Alt letter that types a character and check the warning.
9. Put the pop-up on a second monitor with a different scale. Test cursor, tray, window and screen placement. Move the taskbar, then unplug the display and reopen the pop-up using its last position.

## Actions and on-disk history

1. Make a rule that matches `https://example.com/docs`. Open the link from the action list and pick the matching action with its numbered shortcut. Add a Send to ntfy action directed at the disposable test topic. Give it a global shortcut and copy `sam sample clip` in Notepad. Press the shortcut and check the second client receives those words once.
2. Pause recording and copy a different line. Use the send shortcut and confirm it sends neither that line nor the previous clip. Resume and copy a local scratch file. A manual Send to ntfy can attach it. With the same rule set to run automatically, check that the automatic run skips it.
3. Create a scratch `.ps1` and try opening it through **Open file**. Explorer should reveal it. In the action editor, save a PowerShell action that reads standard input and writes it into a scratch file. Run it on `sam 'quoted' café` and compare the file contents. Import the script as a new action and verify that it requires approval on this PC before running.
4. Copy several invented clips, quit and restart as the same user. Confirm the clips and their labels survive. In a second disposable Windows account, try a copy of the first account's complete `history` folder. Check that it cannot read the clips and that the copied encrypted files remain in place.

## Reports, updates and uninstall

1. In a source build, open **Report a Bug**. Enter `Sample report` and `Clipboard test in Notepad`, clear the details checkbox and close the form. Quit and restart MaccyPlus. Open the bug form and verify the text and checkbox return. Clear the draft before leaving. For a relay-enabled test build, use a local test relay and check the displayed fields against the received test payload.
2. With a local test relay, leave usage data on in setup. After the daily reporting delay, compare **Settings › General › Usage Data › Last report** with the received payload. Check grouped counts and shortcut categories. Search it for a test clip, a rule name and a topic you set earlier. None should appear. Turn usage data off and confirm the app clears Last report.
3. Exercise a signed update with a test feed and key. Install the update while history and a report draft exist, then verify both survive. Test a rollback and verify that the CLI still runs. Test `--background`, `--open`, notification activation and `--quit` with the same install. Expect one running copy at a time.
4. With a test feed, try all three choices for **Pop-up about a new version** in **Settings › General › Updates**, then turn off **Check for new versions every day** and check that the picker is disabled.
5. Open history before a due update pop-up first appears. Check that it waits until history closes. If the update pop-up is already visible, open history where the two windows overlap and check that history opens in front while the pop-up stays visible behind it. Try this with the pop-up at its usual corner and after dragging it. Check that history keeps keyboard focus, Escape closes it, and Alt+Enter pastes into the original control. Choose **Later**, then open the offered version from the tray menu and check that the update window lists all missed releases.
6. Start MaccyPlus, then try `--cleanup` on the installed app executable. Expect failure while the app is running. Quit, uninstall and choose to keep data. Check the Startup entry, notification registration and plugin containers are gone. Reinstall and verify the history is still there. Uninstall again with data removal and confirm the data folder goes too.
7. Put back what was on the clipboard before testing.
