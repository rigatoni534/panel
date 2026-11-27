# Cyrix

Remote management for Windows devices. One executable, two roles:

- **Server mode** — the agent on the managed PC. Starts with Windows, runs in the notification area, accepts secured client connections, runs background commands, streams live telemetry, transfers files, performs power actions and shows its dashboard only when you ask for it.
- **Client mode** — the controller. Save devices, connect with a display name and password, then use the live overview, remote desktop, files, remote console, process list, activity log and power actions.

Status: **M5 Fluent polish and signed distribution**. Server setup, authentication, telemetry, background console jobs, tray agent, dashboard, saved devices, certificate pinning, the client shell, remote console, process management, remote desktop with mouse/keyboard control, file transfer, power actions, the audit log, session management and the Fluent design pass are implemented. Code signing and release packaging are wired up; no certificate is bundled.

---

## Requirements

- Windows 10 1809+ or Windows 11, x64 (arm64 is publishable, but untested)
- .NET 10 SDK to build (not required to run the published executable)
- Windows SDK for `signtool` when signing locally

## Build

```powershell
dotnet build src/Cyrix/Cyrix.csproj -c Release
```

Single-file executable:

```powershell
dotnet publish src/Cyrix/Cyrix.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o dist
```

Or use the release script, which builds, signs when a certificate is supplied, verifies the signature, writes checksums and can create a zip:

```powershell
# Unsigned local build
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 -SkipSign -Zip

# Signed build (PFX + password, timestamped)
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 `
  -CertificatePath C:\keys\cyrix.pfx -CertificatePassword 'pfx-password' -Zip
```

Output:

- `dist/Cyrix.exe` — self-contained single file, no installer or .NET runtime needed
- `dist/SHA256SUMS.txt` — SHA-256 of the executable
- `dist/Cyrix-0.5.0-win-x64.zip` — with `-Zip`: executable, checksum and this README

WPF builds require Windows, or the Windows targeting pack with `EnableWindowsTargeting` (already set in the project) — but the app itself only runs on Windows.

The GitHub Actions workflow in `.github/workflows/build.yml` runs the same script on `windows-latest` for every push and uploads the executable, checksums and zip.

## Code signing

Cyrix is built to be signed with an Authenticode code-signing certificate. No key or certificate is stored in the repository.

Local signing:

```powershell
$env:CYRIX_SIGN_CERT = 'C:\keys\cyrix.pfx'
$env:CYRIX_SIGN_PASSWORD = 'pfx-password'
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 -Zip
```

`scripts/publish.ps1` signs `dist/Cyrix.exe` with SHA-256 and an RFC 3161 timestamp (`http://timestamp.digicert.com` by default), so the signature stays valid after the certificate expires. It finds `signtool.exe` on `PATH` or in the newest Windows 10 SDK under `Program Files (x86)\Windows Kits\10\bin`. Pass `-SkipSign` to make an unsigned build intentionally; without a certificate and without `-SkipSign` the script warns and continues unsigned.

GitHub release signing uses two repository secrets:

| Secret | Contents |
|---|---|
| `CYRIX_SIGN_CERT_BASE64` | Base64 of the `.pfx` file |
| `CYRIX_SIGN_CERT_PASSWORD` | Password for the `.pfx` |

Create the base64 value locally (do not paste the certificate or password into a chat):

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes('C:\keys\cyrix.pfx'))
```

When the secrets are missing, the release workflow produces an unsigned build and logs a warning instead of failing.

Use a publicly trusted code-signing certificate (OV or EV, or a managed signing service such as Azure Trusted Signing). Signing removes the "Unknown publisher" prompt and lets users verify that the binary came from you. A brand-new certificate may still show SmartScreen warnings until Microsoft builds reputation; unsigned binaries usually show them.

Verify a build:

```powershell
Get-AuthenticodeSignature .\Cyrix.exe | Format-List Status, StatusMessage, SignerCertificate
Get-FileHash .\Cyrix.exe -Algorithm SHA256
```

The hash must match `SHA256SUMS.txt`. On Linux or macOS, `sha256sum -c SHA256SUMS.txt` works with the file as published.

## Distribution

There is no installer. Distribution is the single executable:

1. Build (and sign) with `scripts/publish.ps1 -Zip`.
2. Give users `Cyrix.exe` or `Cyrix-0.5.0-win-x64.zip`.
3. They run it and choose **Set up this PC** or **Connect to a PC**.

The release workflow `.github/workflows/release.yml` runs on `v*` tags and attaches `Cyrix.exe`, `SHA256SUMS.txt` and the zip to a GitHub release:

```powershell
git tag v0.5.0
git push origin v0.5.0
```

The version in the tag is checked against `<Version>` in `src/Cyrix/Cyrix.csproj`; a mismatch produces a warning. Builds are self-contained, so the managed PC needs no separate runtime.

There is no auto-update. Replace `Cyrix.exe` with the new release and restart the agent; configuration, DPAPI-protected profiles and the audit log stay in `%LOCALAPPDATA%\Cyrix`.

## First launch

1. Choose **Set up this PC** (server) or **Connect to a PC** (client).
2. Server setup asks for:
   - **Port** — default `6767`
   - **HTTPS** — default off; when on, Cyrix generates a self-signed certificate and shows its SHA-256 fingerprint
   - **Password** — default empty (passwordless), with an explicit acknowledgement
   - **Remote input** — on by default; turn it off for view-only remote desktop
   - **File access** — on by default; turn it off to refuse browsing and transfers
   - **Power actions** — on by default; turn it off to refuse lock, sleep, restart, shutdown and sign-out
   - Start with Windows, add to PATH, Windows Firewall rule
3. The client opens on **Devices**: enter a device name (optional), the server address (`192.168.1.20`, `host:6767` or a full URL), your display name and the password. **Save** keeps the device for later; **Connect** saves it and switches to the live overview.
4. Client pages: **Overview** (CPU, memory, network, uptime, disks, OS, session), **Remote desktop** (live screen, mouse and keyboard, quality presets), **Files** (browse, download, upload), **Console** (`cmd` or PowerShell, streamed output, stop), **Processes** (memory-sorted list, filter, end task), **Activity** (connected clients, disconnect, audit history) and **Power** (lock, sleep, restart, shut down, sign out, cancel).

The client uses the Windows light or dark theme at startup and follows the Windows accent color. **Switch theme** flips it at runtime; all windows update in place.

## Command line

```
cyrix                 First-run picker, otherwise starts the agent in the tray
cyrix --gui           Opens the dashboard of the running instance (or starts it)
cyrix --server        Runs the agent (tray only)
cyrix --client        Opens the client shell
cyrix --setup         Opens the server setup/settings window
cyrix --version       Prints the version
cyrix --help          Prints usage
```

The agent has no window by design; `--gui` signals the running instance over a local named pipe and opens the dashboard.

## What M5 includes

| Area | Implemented |
|---|---|
| Design | Windows 10/11 Fluent shell with Segoe UI Variable typography, rounded cards, acrylic backdrop, light/dark theme from Windows, system accent color with guaranteed contrast, branded welcome screen, per-window icon, status pills, empty states, work-area-aware window sizing, Fluent InfoBar, progress rings and page fade transitions |
| Server | Setup wizard, settings, self-signed HTTPS, certificate fingerprint, start-with-Windows scheduled task, PATH helper, firewall rule, remote-input lock, file-access and power-action locks |
| Security | PBKDF2-SHA256 password verifier, nonce challenge-response login, bearer sessions (12 h absolute, 45 min idle), per-IP rate limiting, passwordless acknowledgement, explicit session revocation on disconnect |
| Telemetry | CPU, memory, disks, network rates, uptime, battery, OS, CPU model, addresses, elevation state |
| Remote desktop | Virtual-screen GDI capture, JPEG frames over an authenticated WebSocket, 3 quality presets, fit-to-window client, active-session indicator and tray notification |
| Remote input | Absolute virtual-desktop mouse movement, left/right/middle buttons, wheel, keyboard down/up with extended-key handling; ignored entirely in view-only mode |
| Files | Browse fixed and mapped drives plus known folders, folder navigation, download with Save dialog, multi-file upload with progress and replace confirmation, 2000-entry listing cap |
| Power | Lock, sleep, restart, shut down, sign out and cancel a pending shutdown; optional delay (0–300 s) and force-close; confirmation on the client |
| Audit | In-memory recent history plus append-only `audit.jsonl`; sign-ins (including failures), commands, process kills, downloads/uploads, power actions, desktop sessions and client disconnects |
| Sessions | Server dashboard lists connected clients and disconnects one; clients can see all sessions in **Activity** and disconnect other clients; revoked tokens stop desktop streaming immediately |
| Console | Background `cmd`/`powershell` jobs, buffered streamed output, stop, survives client disconnects |
| Processes | Remote process list (memory, threads, start time, responsiveness) and end-task action |
| Client UX | Saved devices, DPAPI-protected passwords, pinned certificate fingerprints, connection state card, reconnect/disconnect handling, `Ctrl+1`–`Ctrl+8` page shortcuts |
| Distribution | Self-contained single executable, SHA-256 checksums, optional distribution zip, Authenticode signing with timestamping, tag-driven GitHub releases |
| Transport | REST `/api/v1` plus WebSockets for stats, console and desktop |
| Server UI | Fluent setup wizard, dashboard, audit view, notification-area icon |
| Client | Fluent shell with Devices, Overview, Remote desktop, Files, Console, Processes, Activity and Power pages |

## Security model

- Passwords are never sent over the wire. The client derives the same PBKDF2 key from the salt and iterations, then answers a random 256-bit nonce with HMAC-SHA256. The server stores only the verifier.
- HTTPS is optional. When off, traffic is unencrypted (the login cannot be replayed, but the session, screen and file data would be readable on the network). Use HTTPS outside a trusted LAN.
- The HTTPS certificate is self-signed and stored in `Certificates - Current User\Personal`. The first time a saved device sees an unknown certificate, the client shows its SHA-256 fingerprint and asks before trusting it. The accepted fingerprint is pinned to that device, and later connections to the same certificate do not prompt again.
- Saved device passwords are optional. When **Remember the password** is checked, the password is encrypted with Windows DPAPI (Current User scope) and stored in the client profile; it can only be decrypted by the same Windows account on the same PC.
- Disconnecting explicitly revokes the session token on the server (`POST /api/v1/session/logout`), so the client disappears from the server's connected list immediately instead of waiting for the idle expiry.
- Passwordless mode is allowed for local setups but requires an explicit acknowledgement and is shown as a warning in the dashboard.
- Remote desktop is authenticated by the same bearer session as every other channel. Input is only accepted while a desktop stream is active, and only when the server's **Allow clients to control the mouse and keyboard** setting is on. With it off, the server streams view-only and drops all input messages; the client shows a view-only banner.
- File access is authenticated the same way and can be disabled entirely in server settings. Paths must be fully qualified local paths; UNC and device paths (`\\server`, `\\.\`) are rejected. Uploads write to a temporary file in the target folder and replace the destination only on success.
- Power actions are authenticated, can be disabled in server settings, require a confirmation on the client and are written to the audit log before and after execution.
- Disconnecting a client from the dashboard or the Activity page revokes its token. An active remote-desktop stream validates the token on every frame and stops within a fraction of a second.
- Every sensitive action is recorded in `%LOCALAPPDATA%\Cyrix\audit.jsonl` (rotated at 4 MB) and shown in the dashboard and client Activity page.
- Remote control is visible on the server: the dashboard lists active desktop sessions, the log records who started and ended each one, and a tray notification names the client that opened remote desktop.
- Screen frames, input and file transfers are not encrypted unless HTTPS is enabled. On HTTP, anyone who can observe the network can see them. Use HTTPS outside a trusted LAN.
- The agent runs as the signed-in user with the rights that user has (elevated if the startup task was installed as administrator). Commands, injected input, file access and power actions use those rights. There is no SYSTEM mode and no UAC bypass.
- Cyrix is deliberately visible: notification-area icon, dashboard connection list, audit log, and no stealth, keylogging or antivirus evasion.
- Firewall rule is scoped to private and domain networks. Public networks are blocked by default.
- Signed builds can be verified with `Get-AuthenticodeSignature`; published downloads also include a SHA-256 checksum. An unsigned build is not proof of tampering, but it gives no publisher identity and may trigger SmartScreen.

## Files and registry

- Server config: `%LOCALAPPDATA%\Cyrix\server.json`
- Client profiles: `%LOCALAPPDATA%\Cyrix\client.json` (DPAPI-protected passwords and pinned fingerprints; removable from the Devices page)
- Logs: `%LOCALAPPDATA%\Cyrix\logs\cyrix.log`
- Audit: `%LOCALAPPDATA%\Cyrix\audit.jsonl` (previous file at `audit.jsonl.1`)
- Certificate: Current User certificate store (private key persisted)
- Startup: Scheduled Task named `Cyrix` (`--server` at logon)
- Firewall: inbound TCP rule named `Cyrix`
- PATH: the executable's folder can be appended to the user PATH

## Known limitations

- The agent starts at logon, so it cannot capture the screen before a user signs in (a Windows session limitation).
- Remote desktop cannot cross Windows security boundaries: Ctrl+Alt+Del, the UAC secure desktop, the lock screen and some elevated windows reject injected input. The Windows key and system-level shortcuts may be handled by the local PC first.
- Capture needs an unlocked, interactive desktop session. A locked or disconnected session usually returns a black frame or a capture error (the client reports it and keeps retrying).
- All monitors are captured as one virtual desktop. The client scales the image to fit the window; the quality presets trade resolution, JPEG quality and frame rate for bandwidth.
- Remote desktop is bandwidth-heavy at the Sharp preset. Prefer Balanced or Data saver on Wi-Fi, and HTTPS outside a trusted LAN.
- File access covers local and mapped drives the agent can read. UNC and device paths are refused, protected system folders return their Windows access error, and a folder listing stops at 2000 entries.
- Uploads are capped at 1 GiB per request by the server, and both transfers are cancelled if the client disconnects. Large transfers over slow links show progress but have no resume.
- Power actions use `shutdown.exe` and the Windows power API. Sleep depends on hardware support; sign-out, restart and shutdown require the interactive user's rights (the agent is normally elevated). Lock, sleep and sign-out are immediate; restart and shutdown honour the delay.
- Audit history keeps the last 500 entries in memory and a 4 MB file on disk; older entries are rotated out. Audit entries are not tamper-evident.
- Acrylic translucency depends on Windows composition; on some Windows 10 builds, in high-contrast mode or over Remote Desktop it falls back to a solid background.
- The M5 verification in this repository is a Linux build check (`dotnet build` with the Windows targeting pack). The executable has not been run in this environment; runtime behavior, DPAPI, the console WebSocket, the process list, screen capture/input, file transfer, power actions and the new Fluent visuals must be checked on Windows.
- `scripts/publish.ps1` and Authenticode signing are Windows-only and were not executed here. The GitHub release workflow runs them on `windows-latest` when a `v*` tag is pushed.
- No signing certificate is included. Builds from this repository are unsigned unless a certificate or the release secrets are supplied.
- The executable is self-contained but not an installer: there is no auto-update, repair or uninstall entry. Replace the file to upgrade; delete it, the scheduled task and `%LOCALAPPDATA%\Cyrix` to remove.
- A newly signed binary can still trigger SmartScreen until the publisher builds reputation.

## Roadmap

- **M5 complete** — Fluent polish, code signing support, checksummed single-file distribution and tag-driven releases.

## Client user flow

1. `cyrix --client` (or **Connect to a PC** on first launch).
2. Pick a saved device or add one, then **Connect**. The trust prompt appears only for a new self-signed certificate.
3. **Overview** streams live telemetry; **Remote desktop** shows the screen (click it to send keyboard input); **Files** browses and transfers; **Console** runs `cmd`/PowerShell commands; **Processes** lists and ends remote processes; **Activity** shows and disconnects clients and reads the audit trail; **Power** locks, sleeps, restarts, shuts down or signs out.
4. **Disconnect** (or closing the window) revokes the session on the server.
