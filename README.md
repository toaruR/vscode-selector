# VscodeSelector

[日本語](README.ja.md)

A small Windows tool that lists every open VS Code window as a button labeled with its project name. Click a button to bring that window to the front.

| Vertical | Grid |
|---|---|
| ![Vertical layout](docs/assets/screenshot-vertical.png) | ![Grid layout](docs/assets/screenshot-grid.png) |

![Horizontal layout](docs/assets/screenshot-horizontal.png)

## Features

- Detects VS Code, VS Code Insiders, VSCodium, Cursor and Antigravity IDE windows
- Shows the project name parsed from the window title, plus the edition and remote type (e.g. `stable / wsl: ubuntu`)
- Per-project identicon and highlighted word initials so similar names are easy to tell apart
- Click the button of the window that is already in front to minimize it (toggle)
- `Shift+click` opens the folder; `Ctrl+Shift+click` starts or stops Docker Compose in WSL
- Green borders indicate running Compose containers; orange borders indicate an operation in progress, with periodic checks for external changes
- Same-name projects are disambiguated by remote label, edition, then `#N`
- Frameless, resizable window; the drag bar moves to the short side (left when wide, top when tall)
- Window position and size are remembered across launches
- Keyboard: `Ctrl+1`–`Ctrl+9` activate the N-th button, `Enter` activates the focused one, `Esc` minimizes the selector

## Requirements

- Windows 10 / 11 (x64)
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)

## Install

Download `VscodeSelector.exe` from [Releases](https://github.com/toaruR/vscode-selector/releases/latest) (or [`src/VscodeSelector/bin/publish-fd/VscodeSelector.exe`](src/VscodeSelector/bin/publish-fd/VscodeSelector.exe) in this repo) and run it. No installer is needed.

## Build

```sh
dotnet build src/VscodeSelector -c Release
dotnet test tests/VscodeSelector.Tests

# single-file, framework-dependent exe
dotnet publish src/VscodeSelector -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o src/VscodeSelector/bin/publish-fd
```

## Settings

### Docker Compose

`Ctrl+Shift+click` finds the shallowest `docker-compose.yml` under the project folder and runs `docker compose -f <file> up -d` from its directory. Ties at the same depth use bytewise path order. If any container in that Compose project is running, it runs `docker compose -f <file> stop` instead.

Windows folders use `wslpath` in the default WSL distribution; WSL folders use their connected distribution. Bash, GNU find/coreutils, and Docker Compose V2 must be available in WSL. SSH, Dev Containers, and workspace files are unsupported. If the folder path is missing, use `Shift+click` first to configure the editor's title path.

Status is checked about every five seconds. File discovery is cached for up to 60 seconds (30 seconds when absent); clicks always rediscover the file. Errors appear in the status area and application log.

### Application settings

Optional. `%APPDATA%\VsCodeSelector\settings.json` (comments and trailing commas allowed). Missing or invalid keys fall back to defaults.

| Key | Type | Default | Description |
|---|---|---|---|
| `titleSeparators` | string[] | `[" - "]` | Separators used to split the window title |
| `titlePattern` | string / null | `null` | Regex with a named group `project` |
| `extraProcessNames` | string[] | `[]` | Additional exe names treated as VS Code |
| `sortOrder` | `"name"` / `"zorder"` | `"name"` | Button order |
| `topmost` | bool | `false` | Keep the selector always on top |
| `hideOnActivate` | bool | `false` | Minimize the selector after activating a window |

Logs are written to `%LOCALAPPDATA%\VsCodeSelector\logs\`.

## License

[MIT](LICENSE)
