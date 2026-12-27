<h1 align="center">🔌 Snet.Iot.Daq</h1>

<p align="center">
  <img width="120" height="120" src="https://api.snet.cn/pic/nuget.png" alt="Snet Logo"/>
</p>

<p align="center">
  <b>Open source · Free · Plugin-based · Industrial IoT data acquisition tool</b>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-11.0-blue?logo=dotnet"/>
  <img src="https://img.shields.io/badge/platform-Windows-success?logo=windows"/>
  <img src="https://img.shields.io/badge/Web-Linux%20x64%20%2F%20ARM64-blue?logo=linux"/>
  <img src="https://img.shields.io/badge/license-MIT-green"/>
  <img src="https://img.shields.io/badge/Core-cross--platform-lightgrey"/>
  <img src="https://img.shields.io/github/stars/shunnet/Daq?style=social"/>
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1392jzPEB4/"><b>🎬 Bilibili walkthrough · Why does the dashboard still show the fan as off?</b></a><br/>
  Trace the fan signal from its device address to the MQTT topic and check the forwarding logs.<br/>
  <sub>Mandarin narration · Simplified Chinese subtitles</sub>
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1gskrzxE85/"><b>🎬 Earlier hands-on demo (Bilibili, Chinese)</b></a> ·
  <a href="https://github.com/shunnet/Daq/releases/latest"><b>📥 Download Latest Release</b></a>
</p>

<p align="center">
  <a href="https://snet.cn"><b>🌐 Official Website</b></a> ·
  <a href="https://github.com/shunnet/Daq"><b>📦 GitHub</b></a> ·
  <a href="https://github.com/shunnet/Debug"><b>🔧 Debug Tool</b></a>
</p>

<p align="center">
  English | 📖 <a href="README.md"><b>简体中文</b></a>
</p>

## ✨ About

**Snet.Iot.Daq** is a plugin-based data acquisition tool built on the **Snet.cn industrial communication library**, purpose-built for industrial device data collection.

```
┌────────────────────────────────────────┐
│  Snet.Iot.Daq (WPF desktop / Windows)   │  ← UI layer: MVVM + modern interface
├────────────────────────────────────────┤
│  Snet.Iot.Daq.Web (Web app / Linux)     │  ← UI layer: Blazor Server, browser access
├────────────────────────────────────────┤
│  Snet.Iot.Daq.Core (class library)      │  ← Core layer: business logic / models / services
├────────────────────────────────────────┤
│  Snet.cn industrial comm. library       │  ← Foundation: plugin framework / protocols / utilities
└────────────────────────────────────────┘
```

> 💡 The Core layer has no WPF dependency — the desktop edition (Windows) and the cross-platform Web edition (Linux / ARM64) share the same core business logic.

## 🚀 Features

| Module | Description |
|------|------|
| 🔌 **Plugin Hot-Plug** | Load / unload DAQ / MQ plugins at runtime without restart; same-name plugins support hot update |
| 📡 **OPC UA Server** | Built-in OPC UA Server with authentication, certificates and persistent subscriptions; each device is injected as a dedicated `IDaq`, so OPC client writes are **written back** to the device |
| 📨 **MQTT Broker** | Built-in MQTT broker with client management, authentication and max-connection control |
| 🌐 **WebAPI Service** | Built-in HTTP service (start/stop via WAOn / WAOff) for external system data ingestion |
| 📊 **Real-time Charts** | ScottPlot multi-curve real-time charts with skin switching and historical data |
| 🖥️ **System Monitoring** | Real-time CPU / GPU / RAM dashboards (LibreHardwareMonitor + WMI dual-channel) |
| 🎯 **Byte-Level Parsing** | Visual byte / bit / encoding / data-format configurator for custom protocol parsing |
| 📦 **NuGet Plugin Market** | Browse, download and one-click install Snet ecosystem plugins online |
| 🔢 **Auto Batching** | Smartly merges scattered addresses into batched reads to reduce communication overhead |
| ⚡ **Device Soft Start** | Starts collection automatically on launch — no manual intervention |
| 🔔 **System Tray** | Run minimized in the background, start/stop devices from the tray menu, single-instance guard |
| 🌐 **i18n / 🌓 Themes** | Chinese / English switching · dark / light themes, charts follow the skin |
| 🌐 **Cross-platform Web** | Blazor Server browser access, shares Core with the desktop edition, deploys on Linux x64 / ARM64 |

### 🎯 Use Cases

🏭 Industrial automation data collection · 🔧 PLC / device monitoring systems · 🌐 IoT edge acquisition gateways · 📡 OPC UA / MQTT data relay · 🔬 Custom-protocol device integration

## 🔌 Plugin System

The plugin engine (collectible `AssemblyLoadContext` + streaming loading) is provided by the **Snet.Core** package; this application handles plugin management and orchestration.

### 🔄 Load / Unload Flow

```
Upload ZIP plugin package → auto-extract to plugin directory → create collectible AssemblyLoadContext
→ stream-load assemblies → scan & instantiate IDaq / IMq interfaces → register into IOC container → start collection
```

```
Stop collection → release plugin instance (IAsyncDisposable) → remove IOC registration
→ unload AssemblyLoadContext → GC collect → delete plugin files
```

> 🔁 **Hot Update**: uploading a plugin package with the same name automatically performs "stop device → update → restore running state" — no restart needed.

### 🛠️ Plugin Development

1. Create a .NET class library project and add the NuGet package `Snet.Core` (provides the plugin engine and the `IDaq` / `IMq` interfaces, located in the `Snet.Model.@interface` namespace)
2. Implement the interface methods (`OnAsync`, `OffAsync`, `ReadAsync`, `WriteAsync`, `GetStatusAsync`, etc.)
3. Package the build output directory into a **ZIP** file
4. Upload the ZIP on the "Plugin Settings" page of the app — it loads automatically

> 🤖 **AI-assisted development**: try [Snet.SKILLS](https://github.com/shunnet/SKILLS) — an AI skills collection tailored to the SNET architecture that accelerates plugin development.

## 📡 OPC UA Forwarding (injected IDaq, with write-back)

The desktop and web editions share `Snet.Iot.Daq.Core.handler.UaForwarding`. Once a device starts collecting, Core injects **the `IDaq` object the collection pipeline is using** into the OPC UA server (`OpcUaServiceOperate.RegisterDaqAsync`); the server only borrows it. Snet.Opc then owns node creation, subscriptions and reconnection and writes OPC client writes back to the device. This app no longer creates nodes point by point, maps NodeIds or writes values (about 200 lines of forwarding code removed from each edition), and opens no extra device connection for OPC.

| Item | Description |
|------|-------------|
| **Write-back** | Writes from OPC UA clients are forwarded by the server straight to the device (`IDaq.WriteAsync`) |
| **Node layout** | `address space / device SN·protocol / point address` (separator `·`); a point's NodeId name is its protocol address, e.g. `DB1.DBW0` |
| **Ownership and closing** | The device belongs to the collection pipeline. `OpcUaServiceData.Basics.CloseDaqOnStop` (new in Snet.Opc, `true` by default there) defaults to **false** in the platform: stopping or disposing the OPC UA server only unregisters the devices and never closes or disposes them, so collection is unaffected. Do not set it to true in the platform, or stopping the OPC UA server would close devices that are collecting |
| **Register / unregister** | Registered after collection starts; right after the OPC UA server starts or restarts for every collecting device (including devices whose values never change); plus a free state check before every data batch; registration runs in a background task and never blocks collection. Before a device stops, retries, restarts with new settings or is disposed, it is unregistered with `UnRegisterDaqAsync` (its OPC nodes disappear) and only then unsubscribed and released. After changing device parameters or points, restarting that device registers it again with the new settings; the OPC UA server does not need a restart |
| **Point filtering** | Points with an empty or duplicate name, zero length, an unsupported data type, or a byte block with a manual extend parameter (custom byte decoding) are skipped and listed in the log (the decoded sub-points of the latter do not appear in OPC UA); the rest are published normally |
| **Packing** | With "auto pack" enabled the server packs using the device's own byte order and settings, not the maximum byte length configured in Daq, so the OPC and MQ pipelines may pack at different granularity |
| **Retry** | After a failed registration the retry delay grows 30 s, 60 s … up to 10 minutes; a restarted device (new IDaq object) retries immediately |
| **Known limits** | The server subscribes its own point set on the same device object: if a driver rejects subscribing the same address twice, the OPC points stay "not connected"; unregistering does not unsubscribe the addresses the server subscribed (they go away with the device) |

> 🔒 **Security**: write-back means any client that passes OPC UA authentication can write device points. The Snet.Opc defaults are user `snet` / `123456` and automatic trust of client certificates (`AutoAcceptUntrustedCertificates`); in production change the credentials and turn automatic trust off under "OPC UA server → Modify" first.

> ⚠️ **Dependency**: this feature needs **Snet.Opc 26.316.1 or newer** (it provides `RegisterDaqAsync`, `UnRegisterDaqAsync` and `OpcUaServiceData.Basics.CloseDaqOnStop`; earlier versions do not). `Snet.Iot.Daq.Core/Snet.Iot.Daq.Core.csproj` already references that NuGet package, so a normal build is enough.

## 🌐 Cross-platform Web Edition (Snet.Iot.Daq.Web)

The **Blazor Server Web edition**, sharing all business capabilities of `Snet.Iot.Daq.Core` with the desktop edition — just open it in a browser, no client installation required.

- **Platforms**: Windows / Linux x64 / Linux ARM64 (Raspberry Pi, Phytium, Kunpeng, etc.)
- **UI**: Obsidian & Gold (dark: obsidian base with champagne gold) / Ivory & Bronze (light) themes matching the Snet brand colors, consistent status colors, depth and motion, Chinese / English switching, responsive layout for phones and tablets
- **Feature parity**: plugin hot-plug & hot update, OPC UA server, MQTT broker, WebAPI, auto batching, device soft start
- **Multi-user & security**: two-tier roles — Administrator / Regular User (read-only), failed-login lockout, operation log audit
- **Differences**: no ScottPlot charts, system tray or GPU monitoring (desktop-only features)

### 🐳 Docker Deployment (recommended)

```bash
git clone https://github.com/shunnet/Daq.git && cd Daq
docker compose -f Snet.Iot.Daq.Web/docker-compose.yml up -d --build
# Open http://<server-ip>:5051 in a browser
```

Multi-arch images (linux/amd64 + linux/arm64) are built automatically by GitHub Actions and pushed to `ghcr.io`.

### 🐧 Ubuntu Bare-metal Deployment

```bash
sudo bash Snet.Iot.Daq.Web/deploy/ubuntu-deploy.sh          # installs runtime → publishes → systemd service
sudo bash Snet.Iot.Daq.Web/deploy/ubuntu-deploy.sh --port 8080 --data /srv/snet-daq
```

### 📦 GitHub Actions Multi-platform Packaging

Pushing a `v*` tag automatically produces **linux-x64 / linux-arm64 / win-x64** release packages (with the systemd deployment script) plus **ghcr.io dual-arch Docker images**, and publishes them to [GitHub Releases](https://github.com/shunnet/Daq/releases).

📄 For full deployment details (data persistence / ports / hardening), see [Snet.Iot.Daq.Web/README.DEPLOY.md](Snet.Iot.Daq.Web/README.DEPLOY.md).

## 📦 Installation & Usage (Desktop Edition)

### 📋 Requirements

| Component | Requirement |
|------|------|
| 🖥️ **OS** | Windows 10 (build 19041 or later) / Windows 11 (x64) |
| 🔧 **.NET Runtime** | .NET 11.0 Desktop Runtime |
| 🛠️ **Build Tools** | Visual Studio 2026+ (to compile) |
| 💾 **Disk Space** | ≥ 200 MB |

### 📥 1️⃣ Clone

```bash
git clone https://github.com/shunnet/Daq.git
cd Daq
```

### 🔨 2️⃣ Build

Open `Snet.Iot.Daq.sln` with **Visual Studio 2026** or later, then build Debug or Release.

> ⚠️ OPC UA forwarding depends on a new Snet.Opc that is not yet on NuGet; see the dependency note in "OPC UA Forwarding" above for how to build.

### ▶️ 3️⃣ Run

Launch `Snet.Iot.Daq.exe` from the output directory after building.

> 💡 **Don't want to build?** Download the pre-built ZIP from [GitHub Releases](https://github.com/shunnet/Daq/releases) and unzip to run.

## 👥 Accounts & Permissions (Web Edition Only)

> 💡 The desktop edition (WPF) is single-machine use with no login or permission system; the permission model below applies to the **cross-platform Web edition (Snet.Iot.Daq.Web)** only.

The system uses a two-tier permission model: Administrator / Regular User.

| Role | Permissions |
|------|------|
| **Administrator** | Full access: plugin browsing & settings, address management, project configuration, collection start/stop, WebApi / auto-pack settings, server management, user management |
| **Regular User** | **Read-only**: can only view the Console (device status, system monitoring, run logs) — no operation buttons |

**Default administrator account**: `snet` / `123456`

**Password change on first login** (enforced by the system):

1. Sign in with `snet` / `123456` — the system automatically enters the password change page
2. Enter the current password `123456`, a new password (at least 6 characters) and confirm it
3. Save, then sign in again with the new password

> ⚠️ Change the default password immediately after production deployment; regular users are created by administrators on the "User Management" page.

## 🖥️ Screenshots

### 🖥️ Desktop Edition (WPF / Windows)

<p align="center">
  <img src="images/home.png" width="900"/>
  <img src="images/pb.png" width="900"/>
  <img src="images/ps.png" width="900"/>
  <img src="images/as.png" width="900"/>
  <img src="images/prs.png" width="900"/>
  <img src="images/cs.png" width="900"/>
  <img src="images/ccs.png" width="900"/>
</p>

### 🌐 Web Edition (browser access)

<p align="center">
  <img src="images/w1.png" width="900"/>
  <img src="images/w2.png" width="900"/>
  <img src="images/w3.png" width="900"/>
  <img src="images/w4.png" width="900"/>
  <img src="images/w5.png" width="900"/>
  <img src="images/w6.png" width="900"/>
  <img src="images/w7.png" width="900"/>
  <img src="images/w8.png" width="900"/>
</p>

### 📊 Device Communication Graph (WPF / Web)

<p align="center">
  <img src="images/g1.png" width="900"/>
  <img src="images/g2.png" width="900"/>
  <img src="images/g3.png" width="900"/>
  <img src="images/g4.png" width="900"/>
  <img src="images/g5.png" width="900"/>
</p>

## 📚 Resources & Community

| Channel | Link |
|------|------|
| 🎬 **Demo Video** | [Watch now](https://Snet.cn/YJybu) |
| 🌐 **Official Website** | [snet.cn](https://snet.cn) |
| 📦 **NuGet Plugin Market** | Browse in-app on the "Plugin Settings" page |
| 🐛 **Issues** | [GitHub Issues](https://github.com/shunnet/Daq/issues) — report bugs or feature suggestions |
| 💬 **QQ Group** | [Join group](https://qm.qq.com/q/gPjrD9wGty) — technical discussion and Q&A |
| ⭐ **Star** | If this project helps you, please give it a Star ❤️ |

## 🙏 Acknowledgements

- [Snet.cn](https://snet.cn) — Industrial communication library
- [Snet.Windows.Controls](https://github.com/shunnet/WpfMUI) — WPF control library
- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) — Hardware monitoring
- [ScottPlot](https://scottplot.net) — Scientific charting library
- [sqlite-net](https://github.com/praeclarum/sqlite-net) — Lightweight database

## 📜 License

![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)

This project is licensed under the **MIT** License — free to use, modify and distribute.

📄 Read the [LICENSE](LICENSE) file for the full terms.

> ⚠️ The software is provided "as is"; the author takes no responsibility for the consequences of use.

## 📈 Star History

<a href="https://www.star-history.com/?repos=shunnet%2FDaq&type=date&legend=bottom-right">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=shunnet/Daq&type=date&theme=dark&legend=bottom-right&sealed_token=3Tft7-uvG5B6fob8INAvqe9armRuIkXlOveR3cnY2kXGwaJMMtYWOyq45srnSCO-Dq6_0dPyepq-b8O_4fMB87CqYCIZdawTTa_JHyS2oahHiDr0o_2NTA"/>
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=shunnet/Daq&type=date&legend=bottom-right&sealed_token=3Tft7-uvG5B6fob8INAvqe9armRuIkXlOveR3cnY2kXGwaJMMtYWOyq45srnSCO-Dq6_0dPyepq-b8O_4fMB87CqYCIZdawTTa_JHyS2oahHiDr0o_2NTA"/>
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=shunnet/Daq&type=date&legend=bottom-right&sealed_token=3Tft7-uvG5B6fob8INAvqe9armRuIkXlOveR3cnY2kXGwaJMMtYWOyq45srnSCO-Dq6_0dPyepq-b8O_4fMB87CqYCIZdawTTa_JHyS2oahHiDr0o_2NTA"/>
 </picture>
</a>
