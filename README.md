# Claude Usage Bar

Your Claude subscription's 5-hour and weekly limits, right on the Windows 10 or 11 taskbar.

![The gauge in every color state, on dark and light taskbars](docs/preview.png)

[Türkçe](README.tr.md)

- **Does not touch your credentials.** It asks the official `claude` program for the numbers and never reads its login file.
- **Appears with Claude.** The gauge shows while a Claude window is open and hides when you close it.
- **Small.** One source file and one small `.exe`. Nothing else to install.

Unofficial. Not affiliated with or endorsed by Anthropic.

## Requirements

- Windows 11, or Windows 10 version 1809 or later
- The Claude desktop app
- A Claude subscription. The program uses [Claude Code](https://claude.com/claude-code) if installed, otherwise the copy the desktop app downloads for its Code tab.

## Install

1. Download `ClaudeUsageBar.zip` from the [Releases](https://github.com/NeGitNeGel/claude-usage-bar/releases) page and extract it.
2. Run `install.cmd`. It installs for your user only and needs no administrator rights. If Claude Code is not signed in yet, your browser opens: approve once. This is separate from the desktop app's sign-in.

The files are not code-signed, so Windows may show a SmartScreen warning, and Smart App Control may block the program. Releases are built by GitHub Actions from this source. To check a download:

```
gh attestation verify ClaudeUsageBar.zip --repo NeGitNeGel/claude-usage-bar
```

You can also clone the repository and run `install.cmd` there. It builds the program with the compiler that ships with Windows.

To remove it, run `uninstall.cmd`.

## Use

- **Sign in:** if the gauge says a sign-in is needed, click it.
- **Click** to refresh now. It also refreshes every 5 minutes.
- **Drag** to move it along the taskbar. Left and centered taskbars each remember their own position.
- **Right-click** to show remaining instead of used, reset the position, or exit.

When the taskbar is nearly full, a narrower version is shown automatically. On a small taskbar (Windows 10 small icons) the gauge scales down.

| Color | Used |
|---|---|
| Green | below 50% |
| Yellow | 50-79% |
| Red | 80% and above |
| Gray | not updated for 20 minutes |

## How it works

A hidden process starts at sign-in and waits for a Claude window. While one is open it runs `claude -p /usage` every 5 minutes, which sends no request to a model. The program itself makes no network connections.

## Known limits

- Primary display only.
- Vertical taskbars are not supported.
- Windows 10 support is checked automatically on Windows Server 2022, which has the same taskbar, but has not been tried on a physical Windows 10 PC. Please open an issue if something looks wrong.
- On Windows 10 the taskbar cannot be centered, so that menu entry is hidden.
- Windows has no official way to place things on the taskbar, so a Windows update can break the placement.
- Programs that replace the taskbar are not supported.
- The numbers are read from the text of `/usage`. If that text changes, the gauge shows "no data" until it is updated.

## Development

`build.cmd` builds, `ClaudeUsageBar.exe --test` runs the tests, and `ClaudeUsageBar.exe --preview out.png en 2` draws every state (language, scale).

## License

[MIT](LICENSE)