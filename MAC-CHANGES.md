# Changes in the Mac app, and what happens with them here

One line for each change in the [Mac app](https://github.com/roypadina/maccyplus) since the first Windows version, and for each known gap.
The maintainer decides which changes come to Windows. The Twin workflow lists the changes that have no answer, and is red when the
pin `external/maccyplus` has passed one. States: `to do`, `done` and the commit here, `not for Windows:` and the reason, `no answer yet`.

| What | Mac | Date | State |
|---|---|---|---|
| Anonymous usage data switch in Welcome | `66c8272` | 2026-12-30 | done `9f8f067` |
| MaccyPlus title in clipboard history | – | 2026-12-30 | done `9f8f067` |
| The rule action that runs an Apple Shortcut; Windows runs PowerShell commands, each approved on this PC | – | 2026-12-30 | not for Windows: PowerShell commands do this job; an imported action is kept and shown as unavailable |
| Choice of the menu bar icon and hiding it | – | 2026-12-30 | not for Windows: Windows itself shows or hides icons in the taskbar |
| How often the clipboard is checked | – | 2026-12-30 | not for Windows: Windows tells the app about each copy |
| Rules open programs and scripts | – | 2026-12-30 | not for Windows: they are shown in their folder instead of started |
| A rule that runs by itself uploads copied files | – | 2026-12-30 | not for Windows: files go out only when the user runs the action |
| Texts in other languages | – | 2026-12-30 | not for Windows: the Windows app is in English |
| The Guide and Welcome name the shortcuts that are set, also while they are open | `a3bc039` | 2026-12-30 | done `0762c0e` |
| A typed report (bug or feature request) is back after a quit, an update or a crash | `c28ca8e` | 2026-12-30 | done `337d799` |
| Tests of the history header and pictures from CI | `7d659bf`, `93c3e3d` | 2026-12-30 | not for Windows: tests of the Mac app's own code |
| Version number, release texts, update feed and the README of 2.14.1 | `91d7673`, `254b8f4`, `effe766`, `20ee3ef` | 2026-12-30 | not for Windows: the Mac app's own |
| Settings say when the pop-up about a new version comes (when it is out, once a week, never); a found version always shows in the menu and Settings, with the changes of every missed version; the update pop-up can be moved | `7f394a7`, `fd334d3`, `9411289`, `a50762b`, `a409c61` | 2026-12-31 | done `8174316` |
| Version number, release texts and an older changelog cleaned up for 2.15.0 | `a27bc5b`, `02edb9a`, `f7fba43` | 2026-12-31 | not for Windows: the Mac app's own |
