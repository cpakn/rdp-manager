# RDP Manager

A Windows app that keeps all your remote desktops in one window. Dark theme, English and Russian interface.

[Русская версия](README.ru.md)

![Main window](docs/main.png)

## Features

- Saved servers as a list on the left or as tabs at the top, with a once-a-minute check of whether each one responds
- Remote desktops open inside the app, several at a time
- Two desktops side by side, with an adjustable split
- Drag a server out of the list to open it in its own window; a running session moves without reconnecting
- Automatic reconnect when the connection drops
- Reopens your last desktops at startup
- Types text into the remote desktop as keystrokes, for VM consoles and other places where pasting doesn't work
- Exports and imports servers, with passwords optionally included and encrypted with a passphrase
- Clear explanations when a connection fails

![Side by side](docs/split.png)

*The screenshots use the small test server from this repository, so the desktops show a test pattern.*

## Download

Get `RDP_Manager_Setup.exe` from the [latest release](https://github.com/cpakn/rdp-manager/releases/latest). It installs for your account only and needs no administrator rights. The file is not code-signed, so Windows may show a SmartScreen warning.

## Requirements

- 64-bit Windows 10 or 11, or Windows Server with Desktop Experience
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64)

## Language

The interface is Russian on a Russian Windows and English everywhere else. Change it any time in **☰ → Settings → Language**; open desktops stay connected. The installer follows Windows too, or takes `/en` or `/ru`.

## Your data

Everything is stored in `%APPDATA%\RdpManager`:

- `config.json`: servers and settings. Passwords are encrypted with Windows DPAPI, so they can only be read under your Windows account on that PC.
- `rdp.log`: a connection log. It contains server addresses, so check it before attaching it to a bug report.

The app does not check the identity of the servers it connects to, so use it on networks you trust or over a VPN.

## Building

Install the .NET 10 SDK and run `build.cmd`. It creates:

- `out\RDP_Manager_Setup.exe`: the installer, which needs no administrator rights
- `out\RDP_Manager\`: the portable version

## Source layout

| File | Purpose |
|---|---|
| `RdpManager\MainForm.cs` | Main window, server list and tabs, context menu |
| `RdpManager\MainForm.Panes.cs` | Side-by-side view, detached windows, drag and drop |
| `RdpManager\RdpSession.cs` | One RDP session: connecting, resizing, reconnecting |
| `RdpManager\RdpAxHost.cs` | Host for the Windows RDP control (mstscax) |
| `RdpManager\L.cs` | Interface language; both texts sit side by side in the code as `L.T("ru", "en")` |
| `RdpManager\Transfer.cs` | Export and import (`.rdpm` files) |
| `RdpManager\Dpapi.cs` | Password encryption |
| `RdpManager\tools\test_rdp_server.py` | Small local RDP server for tests; no sign-in |
| `Installer\` | Per-user installer |

## UI test

`RdpManager.exe --uitest <folder>` drives the real window and writes a report and screenshots to the folder. It needs `test_rdp_server.py` running and `RDPM_HOME` pointing to a separate settings folder. In that folder's `config.json`, the first three servers must point to the test server and the fourth to a closed port. Without `RDPM_HOME` the test does not start.

## License

The code is under the [MIT license](LICENSE). The artwork (icon, banner and animated background) is not covered by it.
