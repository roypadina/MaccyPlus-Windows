# Changelog

All notable changes to MaccyPlus for Windows. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

## [2.15.0] - 2027-01-06

### Added

- Choose when a pop-up tells you about a new version: when it is out, once a week or never. The tray menu and Settings always show it, with the changes of every version you missed.
- Move update pop-ups or ask to be reminded later.

### Fixed

- After a silent install, no usage data is sent until Welcome has shown its switch, also after an update.
- Welcome keeps Done and the usage data switch in view on low screens, for example at 150 % on a 1920x1080 display.

## [2.14.1] - 2026-12-30

The first public version, a beta. MaccyPlus keeps a searchable history of what you copy and offers actions for it: open a ticket, search the web, paste as plain text, send it to your phone. It does what MaccyPlus for the Mac does in version 2.14.0. MaccyPlus is an independent fork of Maccy. It is not affiliated with or endorsed by Maccy or its author.

### Added

- Clipboard history for text, formatted text, HTML, pictures and files, with search, pins, labels and notes. It is encrypted for your Windows account.
- A pop-up on Win+Alt+C that works from the keyboard alone: search, choose, paste, paste without formatting, pin, edit, delete, and several clips one after the other. Its preview shows the whole clip, the program it came from and what you can do with it.
- Rules that offer actions for what you copy, such as opening a ticket, searching the web, showing a file or sending the copy to an ntfy topic. Each action can have its own shortcut, and a rule can run by itself.
- Plugins in the Mac app's format, from the same marketplace. Their JavaScript runs in a sandbox and needs your permission for files and the network.
- Privacy: copies that a password manager marks are never kept or sent. You can ignore programs, formats and patterns, turn recording off, or skip only the next copy.
- The `maccyplus` command for scripts and agents: history, rules, plugins, terminal apps and settings.
- Settings, Welcome, a guide and an About window, dark and light.
- Bug and feature reports without a GitHub account, and anonymous usage data that you can look at and turn off, from the Welcome on.
- A setup for one user without administrator rights, and signed updates. A new version that does not start is replaced by the one before.
