# MeshPilot

A tiny Windows tray app that keeps your PC on the **fastest node of a mesh Wi-Fi network**.

Mesh systems broadcast one network name from several access points, and Windows usually joins whichever one has the strongest signal. That isn't always the fastest: a satellite with a strong signal can be slow because of its wireless backhaul. MeshPilot scans the nodes, measures the real speed through each one, pins the fastest, and moves you back if Windows roams away.

<p align="center">
  <img src="docs/tray-light.png" width="49%" alt="MeshPilot flyout above the Windows 11 tray, light theme">
  <img src="docs/tray-dark.png" width="49%" alt="MeshPilot flyout during a speed test, dark theme">
</p>

## Features

- **Snoop:** lists every access point (BSSID) that broadcasts your current network, with signal, band, channel and last measured speed. You can name the nodes ("Main router", "Upstairs" and so on).
- **Speed test:** *Find fastest node* connects to each node in turn, downloads for a few seconds over several streams, and pins the winner.
- **Pinning:** connect to and pin any node with one click. If Windows roams to another node, MeshPilot switches back within a few seconds, but only when the pinned node is visible with a usable signal, so it never leaves you offline.
- **Tray icon at a glance:** the icon is a network-node glyph.
  - Colour shows state: green = on the pinned node, amber = on another node, blue = testing, grey = offline.
  - Filled nodes show signal strength.
- **Windows 11 look:** a rounded flyout that follows your light/dark theme and accent colour.
- **Small:** a ~300 KB single `.exe` with no admin rights and no background services. It uses the native Windows WLAN API.

## Download

Grab the latest exe from **[Releases](https://github.com/bogdanspn/meshpilot/releases/latest)**:

- `MeshPilot-x.y.z-win-x64.exe`: about 0.3 MB, needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- `MeshPilot-x.y.z-win-x64-standalone.exe`: about 47 MB, runs on any Windows 10/11 x64 with nothing to install

There's no installer: put the exe anywhere (for example `%LOCALAPPDATA%\Programs\MeshPilot`) and run it. Turn on **Start with Windows** in the flyout to launch it at sign-in (HKCU Run key, no admin needed). The exe isn't code-signed yet, so SmartScreen may warn on first run: choose **More info**, then **Run anyway**.

## Build from source

Requires Windows 10/11 and the .NET 10 SDK.

```powershell
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish
```

Releases are built by GitHub Actions: pushing a tag like `v0.2.0` publishes both exes with SHA-256 checksums.

## Usage

Click the tray icon to open the flyout.

| Action | How |
|---|---|
| Connect to a node | Hover its card, click the Wi-Fi icon (it stays green on the node you are connected to) |
| Pin / unpin a node | Pin button on the card |
| Rename a node | Pencil icon, double-click the name, or right-click the card. Type, then Enter to save or Esc to cancel |
| Find and pin the fastest node | **Find fastest node** (you'll see a short Wi-Fi drop for each node it switches to) |

Settings live in `%APPDATA%\MeshPilot\settings.json`, and the log is `meshpilot.log` in the same folder.

| Setting | Default | Meaning |
|---|---|---|
| `MinSignal` | `40` | Only switch to a node with at least this signal quality (0 to 100) |
| `SkipTwoPointFour` | `true` | Ignore 2.4 GHz access points |
| `TestUrl` | Cloudflare speed endpoint | File downloaded during the test. Point it at a server **on your LAN** to measure Wi-Fi + mesh backhaul only, without internet noise |
| `TestSeconds` / `TestStreams` | `6` / `4` | Length and parallelism of each node's test |

### Command line

```text
MeshPilot.exe --selftest <file>     dump adapter, connection, visible BSSIDs and a speed probe to a text file
MeshPilot.exe --connect <bssid>     connect to a specific access point once
MeshPilot.exe --preview <dir>       render the flyout (light/dark) and icons to PNG
MeshPilot.exe --make-ico <file>     write the multi-size app icon
```

## How it works

Windows can't permanently lock a network profile to one access point, but `WlanConnect` accepts a *desired BSSID list*. MeshPilot uses it to join a specific node, then watches the connection every 3 s. It re-pins with a 45 s cooldown, so it never fights Windows in a loop.

## Privacy

Everything stays on your machine. The only network traffic MeshPilot makes is the speed-test download from `TestUrl` (Cloudflare by default) and pings to your default gateway.
