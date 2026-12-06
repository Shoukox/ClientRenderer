<p align="center">
  <img src="ClientRenderer.GUI/Assets/Images/logo.png" alt="Sosu! logo" width="150" />
</p>

<h1 align="center">Sosu! Client Renderer</h1>

<p align="center">
  A distributed .NET worker that turns osu! replay files into ready-to-publish videos.
</p>

<p align="center">
  <a href="https://github.com/Shoukox/ClientRenderer/releases"><img alt="Latest release" src="https://img.shields.io/github/v/release/Shoukox/ClientRenderer?color=8b5cf6"></a>
  <img alt=".NET 9 and 10" src="https://img.shields.io/badge/.NET-9%20%7C%2010-512BD4?logo=dotnet">
  <img alt="Avalonia 12" src="https://img.shields.io/badge/Avalonia-12-6B57FF">
  <img alt="Rendering" src="https://img.shields.io/badge/rendering-GPU%20%7C%20CPU-22c55e">
</p>

Client Renderer is the data-plane component of the Sosu! video rendering platform. It can be installed on multiple rendering machines; every instance authenticates with the central server, advertises its availability, pulls an assigned job, renders it locally, and uploads the result.

The control plane lives in the separate [`SosuWeb.Render`](https://github.com/Shoukox/SosuWeb/tree/main/SosuWeb.Render) service. Keeping scheduling on the server and expensive media work on replaceable workers makes it possible to scale rendering capacity by adding ordinary GPU-equipped computers.

## Highlights

- **Distributed pull-based workers** — renderer nodes need outbound HTTP access only, which makes machines behind NAT easy to add.
- **Priority-aware scheduling** — the server assigns queued jobs to active, idle renderers according to their benchmark-derived performance score.
- **Two rendering backends** — standard replays use [danser-go](https://github.com/Wieku/danser-go); other rulesets and opt-in jobs use the experimental renderer.
- **Resilient media pipeline** — local beatmap caching, multiple download providers, HTTP retries, cancellable child processes, and retryable chunk uploads.
- **Operational desktop app** — Avalonia GUI, tray integration, live connection/render status, a list of the renderers online on the server, localized UI, logs, startup launch, sleep blocking (Windows and Linux), a one-click cleanup of the downloads folder, and Velopack updates.
- **Headless mode** — a CLI host is included for unattended renderer nodes.

## Architecture

```mermaid
flowchart LR
    Requester["Bot / API client"]

    subgraph Control["Central control plane · SosuWeb.Render"]
        API["ASP.NET Core API<br/>authentication · queue · scheduling"]
        DB[("PostgreSQL<br/>jobs · renderer state")]
        Files[("Replay / video storage")]
        Recovery["Recovery services<br/>offline and stuck jobs"]

        API --> DB
        API --> Files
        Recovery --> DB
    end

    subgraph Fleet["Renderer fleet · 1..N machines"]
        Worker["ClientRenderer<br/>asset preparation · progress · upload"]
        Engines["danser-go / experimental renderer<br/>FFmpeg · GPU or CPU encoding"]
        Worker --> Engines
    end

    Sources["osu! API<br/>beatmap mirrors"]

    Requester -->|".osr + render settings"| API
    API -->|"job status + video URL"| Requester
    Worker -->|"JWT · heartbeat · job polling<br/>progress · MP4 chunks · metadata"| API
    API -->|"assigned job · replay · skin"| Worker
    Sources -->|"beatmapset assets"| Worker
```

Workers keep reusable assets locally, while job ownership and renderer state remain centralized. A PostgreSQL-backed distributed lock serializes assignment decisions, so multiple API instances cannot hand out the same queued job.

For a standalone, presentation-sized version, see [`docs/architecture.html`](docs/architecture.html).

## Render lifecycle

1. An authorized requester sends an `.osr` replay and render settings to `SosuWeb.Render`.
2. Each renderer obtains a role-scoped JWT through the client-credentials flow, sends heartbeats, and polls for work.
3. The server atomically assigns the oldest queued job to the highest-priority active renderer.
4. The worker downloads and decodes the replay, resolves the beatmap through its cache/provider chain, prepares the skin, and selects a rendering backend.
5. While the child renderer is running, Client Renderer reports progress and watches for server-side cancellation.
6. The finished MP4 is uploaded in 5 MiB chunks. The worker then creates a thumbnail, reports metadata, and marks the job complete.

### Failure handling

| Mechanism | Behaviour |
| --- | --- |
| Renderer heartbeat | Sent every 10 seconds; the server releases a renderer's active job after it becomes unavailable. Every minute the heartbeat also reports the ClientRenderer version; an update request is applied only between render jobs. |
| Safe assignment | A PostgreSQL distributed lock and explicit renderer/job state prevent duplicate ownership. |
| Stuck-job detection | A background service closes jobs that have not reported render activity for 10 minutes. |
| HTTP resilience | Transient requests use bounded retries with jitter; each video chunk has up to five upload attempts. |
| Cancellation | The worker checks job state every 2 seconds and terminates the local renderer process when cancelled. |
| Asset acquisition | Beatmaps are cached and validated by hash, with Syui, Sayobot, Mino, and osu! used as fallback providers. |

## Technology

| Area | Stack |
| --- | --- |
| Worker | C#, .NET 9/10, dependency injection |
| Desktop | Avalonia UI 12, MVVM, system tray, localization |
| Rendering | danser-go, osu-replay-viewer, FFmpeg/FFprobe |
| Networking | REST over HTTP, OAuth 2.0 client credentials, JWT, Polly |
| Operations | Serilog, Velopack automatic updates |
| Control plane | ASP.NET Core, Entity Framework Core, PostgreSQL distributed locks |

## Repository layout

```text
ClientRenderer/
├── ClientRenderer/                    # Worker core, server connection, render pipeline
├── ClientRenderer.GUI/                # Avalonia desktop host
├── ClientRenderer.CLI/                # Headless command-line host
└── docs/                              # Architecture material
```

The worker core is UI-agnostic: both hosts compose the same downloader, connection, rendering, thumbnail, and update services through dependency injection.

## Getting started

### Prerequisites

- .NET 10 SDK to build the complete solution
- Windows x64 or Linux x64
- osu! API v2 credentials and a valid `osu_session` cookie
- renderer OAuth credentials issued by `SosuWeb.Render`
- an NVIDIA encoder (`h264_nvenc` or `av1_nvenc`) or `libx264` for CPU encoding

The GUI downloads supported danser-go and experimental-renderer binaries when they are missing. At startup, and then at most once per hour before polling for another job, it checks the latest `osu-replay-viewer-continued` release and replaces an older experimental renderer automatically. If GitHub is temporarily unavailable, an already installed renderer is kept and used.

### Build from source

```bash
git clone https://github.com/Shoukox/ClientRenderer.git
cd ClientRenderer

dotnet restore ClientRenderer.slnx
dotnet build ClientRenderer.slnx --configuration Release
dotnet run --project ClientRenderer.GUI/ClientRenderer.GUI.csproj
```

### Automated releases

Releases are built by GitHub Actions. Ordinary commits do not publish
anything. To release version `2.0.10`, create a commit with this subject and
push it to the `avalonia` branch:

```bash
git commit -m "release: 2.0.10"
git push origin avalonia
```

The workflow publishes Windows and Linux Velopack assets for both hosts
(installers, AppImages, packages and checksums) and creates the `2.0.10`
GitHub Release. The same process can be started manually from **Actions → Build and publish
ClientRenderer → Run workflow** by entering a version.

| Host | Velopack `packId` | Channels | Assets |
|---|---|---|---|
| GUI | `SosuBot.ClientRenderer` | `win`, `linux` | `SosuBot.ClientRenderer-win-Setup.exe`, `SosuBot.ClientRenderer.AppImage`, … |
| CLI | `SosuBot.ClientRenderer.CLI` | `win-cli`, `linux-cli` | `SosuBot.ClientRenderer.CLI-win-cli-Setup.exe`, `SosuBot.ClientRenderer.CLI-linux-cli.AppImage`, … |

Each installed host updates only from its own channel. Never change the packId
or channels of a published host: installed copies would stop updating.

For a local release, install the Velopack CLI once and run:

```powershell
dotnet tool install --global vpk --version 1.2.161
powershell -ExecutionPolicy Bypass -File .\scripts\publish-gui-release.ps1 -Version 2.0.10
```

On Linux, install `squashfs-tools` for AppImage packaging and run the bash
script, which needs no PowerShell. It packs the GUI (`release-assets/`) and
the self-contained CLI (`release-assets-cli/`) with the same packIds,
channels and checksum files as the CI job; add `gui` or `cli` to pack only one:

```bash
sudo apt-get install squashfs-tools   # Arch: sudo pacman -S squashfs-tools
dotnet tool install --global vpk --version 1.2.161
./scripts/publish-linux-release.sh 2.0.10
```

With PowerShell installed, the `.ps1` scripts work on Linux too:

```bash
pwsh ./scripts/publish-gui-release.ps1 -Version 2.0.10 -Runtime linux-x64 -Channel linux -MainExecutable ClientRenderer.GUI
pwsh ./scripts/publish-cli-release.ps1 -Version 2.0.10 -Runtime linux-x64
```

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish-cli-release.ps1 -Version 2.0.10 -Runtime win-x64
```

The old commands in `ClientRenderer.GUI/publish-update-commands.txt` are kept
as a pointer to this script; uploading the generated files through the GitHub
website is no longer required.

On first launch, the worker creates the missing files in its `settings`
directory and exits until they are populated.

On Linux/AppImage, this directory is stored at
`~/.local/share/ClientRenderer/settings`; the AppImage itself is mounted
read-only. A Debug build keeps everything (`settings/`, the GUI's `settings.json`, `logs/`, `videos/`,
`downloads/`, `danser/`, `experimental-renderer/`) in its build folder instead, e.g.
`ClientRenderer.GUI/bin/Debug/net9.0/settings`, and downloads its own copy of the backends.

```text
settings/
├── cookie.txt
├── osu-api.json
└── renderer-settings.json
```

Example `osu-api.json`:

```json
{
  "ClientId": 12345,
  "ClientSecret": "<osu-api-v2-secret>"
}
```

Example `renderer-settings.json`:

```json
{
  "client-id": 42,
  "client-secret": "<renderer-secret>"
}
```

`cookie.txt` contains only the value of the `osu_session` cookie. These three files contain secrets and must never be committed.

The server URL, default encoder, language, and desktop behaviour are stored in the application settings. They can be edited from the status/settings pages.

### Run a headless node (CLI host)

The CLI host is released together with the GUI as its own self-contained Velopack package, so a render server
needs no .NET runtime. Like the GUI, it downloads danser-go and the experimental renderer when they are missing,
keeps the experimental renderer up to date, and reports the same version as the GUI (`Version.props`).

**Linux (x64).** Download `SosuBot.ClientRenderer.CLI-linux-cli.AppImage` from the latest
[release](https://github.com/Shoukox/ClientRenderer/releases/latest) and run it:

```bash
chmod +x SosuBot.ClientRenderer.CLI-linux-cli.AppImage
./SosuBot.ClientRenderer.CLI-linux-cli.AppImage --server https://render.example.com --encoder h264_nvenc
```

An AppImage needs FUSE 2 (`libfuse2`, on Ubuntu 24.04 `libfuse2t64`). Where FUSE is unavailable (for example in
a container), set `APPIMAGE_EXTRACT_AND_RUN=1` before starting it. Everything the node keeps (`settings/`, `logs/`,
`videos/`, `downloads/`, `danser/`, `experimental-renderer/`) is in `$XDG_DATA_HOME/ClientRenderer` or
`~/.local/share/ClientRenderer`, the same place the Linux GUI uses.

**Windows (x64).** Install `SosuBot.ClientRenderer.CLI-win-cli-Setup.exe` (or unpack
`SosuBot.ClientRenderer.CLI-win-cli-Portable.zip`) and run `ClientRenderer.CLI.exe` with the same arguments from
a terminal. The installer puts it in `%LocalAppData%\SosuBot.ClientRenderer.CLI\current\`; `settings/`, `logs/`,
`videos/` and `downloads/` are in `%LocalAppData%\SosuBot.ClientRenderer.CLI\`, separate from the GUI (the
portable copy keeps them next to the executable). The installer starts the CLI once without arguments, which
only prints the usage.

**First start.** The node creates empty files in `settings/` (see above) and exits until you fill them in. Then
it installs the backends and starts taking jobs.

| Argument | Meaning |
|---|---|
| `-s`, `--server` | Render server URL, required. |
| `-e`, `--encoder` | `h264_nvenc` (default), `av1_nvenc` or `libx264` for CPU encoding. |

**Updates.** An installed node checks its own channel (`linux-cli` / `win-cli`) at start and again when the
server asks or at most once per hour while idle, only between jobs. It applies the update and restarts with the
same arguments. A node started with `dotnet run` or from an unpacked publish folder does not update itself.

**Stopping.** Press Ctrl+C (or send SIGINT): the node stops the current work and exits. To keep a node running,
start it from a service manager. For systemd, set `KillSignal=SIGINT` (SIGTERM skips the clean stop),
`Restart=always` and `RestartSec=30`: a self-update starts the new version as a new process, and the node exits
with code 0 even when the settings are missing.

From source:

```bash
dotnet run --project ClientRenderer.CLI/ClientRenderer.CLI.csproj -- \
  --server https://render.example.com \
  --encoder h264_nvenc
```

<details>
<summary><strong>Renderer API contract</strong></summary>

The worker primarily uses these control-plane endpoints:

| Method | Endpoint | Purpose |
| --- | --- | --- |
| `POST` | `/jwt` | Exchange renderer credentials for a scoped access token |
| `POST` | `/render/heartbeat` | Refresh renderer liveness; every minute sends `X-Client-Renderer-Version` and may return an idle-update request |
| `POST` | `/render/get-next-render-job` | Pull the next assigned job |
| `POST` | `/render/download-replay` | Download the assigned replay |
| `POST` | `/render/report-rendering-progress` | Update progress and job activity |
| `POST` | `/render/upload-replay-videofile` | Upload an MP4 chunk |
| `POST` | `/thumbnails/upload` | Upload the generated preview |
| `POST` | `/render/finish-rendering` | Complete the job and release the worker |

</details>

## Related projects

- [`SosuWeb.Render`](https://github.com/Shoukox/SosuWeb/tree/main/SosuWeb.Render) — central API, queue, scheduler, storage, and renderer monitoring
- [danser-go](https://github.com/Wieku/danser-go) — primary osu!standard replay renderer
- [osu-replay-viewer-continued](https://github.com/Shoukox/osu-replay-viewer-continued) — experimental multi-ruleset renderer

---

osu! is a trademark of ppy Pty Ltd. This project is not affiliated with or endorsed by ppy Pty Ltd.
