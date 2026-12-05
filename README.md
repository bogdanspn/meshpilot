# MeshPilot

A tiny Windows tray app that keeps your PC on the **fastest node of a mesh Wi-Fi network**.

Mesh systems broadcast one network name from several access points, and Windows usually joins whichever one has the strongest signal. That isn't always the fastest: a secondary node with a strong signal can be slow because of its wireless backhaul. MeshPilot scans the nodes, measures the real speed through each one, pins the fastest, and moves you back if Windows roams away.

<p align="center">
  <img src="docs/meshpilot-0.2.5-light.png" width="49%" alt="MeshPilot flyout above the Windows 11 tray, light theme">
  <img src="docs/meshpilot-0.2.5-dark.png" width="49%" alt="MeshPilot flyout during a speed test, dark theme">
</p>

## Features

- **Snoop:** finds every mesh node that broadcasts your network and groups its radios (2.4, 5 and 6 GHz) on one card, with signal, channel and last measured speed per radio. Nodes are named automatically and vendor-neutrally: the one wired to your internet (your gateway) becomes **Main node**, the others **Node 2**, **Node 3** and so on, matching the number on each card. You can rename any of them.
- **Speed test:** *Find fastest node* connects to each radio in turn, downloads for a few seconds over several streams, and pins the winner. You can also test a single radio from its row, and MeshPilot returns you to where you were.
- **Pinning:** connect to and pin any radio with one click. If Windows roams to another node, MeshPilot switches back within a few seconds, but only when the pinned radio is visible with a usable signal, so it never leaves you offline.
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
| Connect to a radio | Hover its row, click the Wi-Fi icon (it stays green on the radio you are connected to) |
| Test one radio | Hover its row, click the lightning icon |
| Pin / unpin a radio | Pin icon on its row |
| Rename a node | Pencil icon, double-click the name, or right-click the card. Type, then Enter to save or Esc to cancel |
| Find and pin the fastest radio | **Find fastest node** (you'll see a short Wi-Fi drop for each radio it switches to) |

Settings live in `%APPDATA%\MeshPilot\settings.json`, and the log is `meshpilot.log` in the same folder.

| Setting | Default | Meaning |
|---|---|---|
| `MinSignal` | `40` | Only switch to a node with at least this signal quality (0 to 100) |
| `SkipTwoPointFour` | `true` | Ignore 2.4 GHz radios |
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

Each radio of a mesh node has its own BSSID, and a node's radios share all but the last byte, which is how MeshPilot groups them. Windows can't permanently lock a network profile to one access point, but `WlanConnect` accepts a *desired BSSID list*. MeshPilot uses it to join a specific node, then watches the connection every 3 s. It re-pins with a 45 s cooldown, so it never fights Windows in a loop.

## Privacy

Everything stays on your machine. The only network traffic MeshPilot makes is the speed-test download from `TestUrl` (Cloudflare by default) and pings to your default gateway.

Windows treats Wi-Fi scans and reading the access point you're connected to as location data, so the taskbar shows **Location in use by MeshPilot** while it does that. MeshPilot doesn't poll in the background. It listens for Windows Wi-Fi events (connect, disconnect, roam, signal change) and only scans when you open the flyout, run a speed test, or after Windows roams you off the pinned radio. A scan less than 30 seconds old is reused, and if the pinned radio stays missing it checks again after 2, 4, 8 and up to 30 minutes. If location access for desktop apps is turned off in Windows settings, MeshPilot can't see the individual radios.
