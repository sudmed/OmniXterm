# OmniXterm

> [Русская версия](README.ru.md) | [License: Apache-2.0](LICENSE)

**OmniXterm** is a fast, native, zero-telemetry all-in-one terminal, remote session manager, and DevOps/network toolkit for **Windows 10 (build 19041+) and Windows 11 (x64)**.

Built on **.NET 10 LTS**, **Avalonia UI 11 (Skia GPU)**, and native Windows APIs — without Chromium/WebView2 overhead.

> **Status:** Active development (see `.agent/state/TASK_QUEUE.json` for roadmap `M0`–`M7`).

## Key Features

### Terminal & Workspace
- **GPU-Accelerated Terminal Emulator:** Custom zero-allocation `Span<byte>` VT100/VT220/xterm-256color/TrueColor (24-bit) parser, crisp HiDPI rendering (100%–200%), font ligatures, and SGR 1006 mouse support.
- **High-Capacity Scrollback & Search:** Configurable up to 1,000,000 lines with compressed spill-to-disk, incremental plain/regex search (`F3`/`Shift+F3`), and non-backtracking regex syntax highlighting for logs and network CLI.
- **Flexible Layout:** Tabs, arbitrary recursive split panes, quick grid presets (1/2/4/6/9), tab tear-off/dock-in between windows, Focus/Zen mode, and multi-line paste confirmation guard.
- **Automatic Session Logging:** Plain text, raw ANSI, or HTML logs with filename templates and automatic secret redaction.
- **Command Palette & Themes:** Instant `Ctrl+Shift+P` palette, native Fluent Dark/Light/High-Contrast themes (with Windows 10 DWM dark titlebar), and Windows Terminal / iTerm2 color scheme importers.

### Protocols & Remote Access
- **SSH Engine:** Modern cryptography by default (Ed25519, ECDSA, ChaCha20-Poly1305, AES-GCM) with per-session opt-in legacy crypto, strict `known_hosts` TOFU/MITM protection, multi-hop `ProxyJump`, SOCKS4/5 & HTTP CONNECT proxies, keep-alive, and scrollback-preserving auto-reconnect.
- **SSH Keys & Agent Bridge:** Built-in KeyGen and converter (OpenSSH, PEM/SEC1, PKCS#8, PuTTY PPK v2/v3), native Windows OpenSSH Agent pipe + Pageant bridge + built-in agent with forwarding confirmation.
- **Integrated SFTP / SCP / FTP / FTPS Browser:** Docked file panel with auto-follow terminal directory (OSC 7), optional 2-panel Commander mode, local↔remote and remote↔remote Drag-and-Drop, async Transfer Queue (pause/resume/conflict policies), and external editor auto-sync (VS Code, Notepad++).
- **Native Windows RDP & VNC:** Embedded native `mstscax.dll` RDP host (NLA/CredSSP, RD Gateway, Smart Sizing, Dynamic Display Update, redirection) and async VNC (RFB 3.3–3.8, VeNCrypt/TLS, Tight/ZRLE/Hextile).
- **Managed X11 Server Sidecar:** Isolated X11 server with mandatory SHA-256 binary verification, per-session 128-bit `MIT-MAGIC-COOKIE-1` auth, auto-`DISPLAY` injection, and multiwindow/windowed/fullscreen modes.
- **Local Shells, Containers & Serial:** Windows ConPTY (PowerShell 7, Windows PowerShell, CMD, Git Bash, WSL2 auto-detection, optional portable BusyBox-w32), Docker & Kubernetes interactive exec, Serial/COM (SetupAPI friendly names, up to 4M baud, HEX mode, X/Y/ZMODEM), Telnet (RFC 854 IAC), and opt-in Rsh.

### Sessions, Automation & Tunneling
- **Unlimited Session Tree:** Nested folders with hierarchical setting inheritance, tags, color badges, favorites, recent history, and instant fuzzy search (10k+ sessions).
- **Live Sync & Importers:** Auto-reloading OpenSSH `~/.ssh/config` (`Include`, `Match`, `ProxyJump`) plus importers for PuTTY, `.rdp`, Ansible INI/YAML, CSV/JSON, and MXT Sessions (`*.mxtsessions`).
- **SSH Tunnel Manager:** Local (`-L`), Remote (`-R`), and Dynamic SOCKS5 (`-D`) tunnels, jump chains, named groups, auto-start, exponential-backoff reconnect, and live traffic/latency metrics.
- **Multi-Execution:** Live keystroke mirroring and Command Staging Bar across selected panes or tag groups, red visual warning banner for `prod`/`critical` hosts, and dangerous command confirmation guard (`rm -rf`, `mkfs`, `dd`, `reboot`, `DROP TABLE`, etc.).
- **YAML Macro Engine & Recorder:** Git-friendly YAML DSL (`expect`, `send`, `send_line`, `send_key`, `wait_ms`, `prompt_var`, Vault-backed `send_secret`), live keystroke recorder, and `OnConnect`/hotkey bindings.

### Built-in Network Servers (Safe-by-Default)
- **Daemons:** HTTP/HTTPS file server, SFTP, FTP/FTPS, TFTP, TCP/UDP Echo & Sink, Iperf-compatible benchmark server, and local Cron scheduler.
- **Safe Defaults:** Bound to `127.0.0.1` and `Read-Only` by default, optional TTL auto-stop, one-time credentials, path-traversal protection, and live connection audit log.

### Network & System Utilities
- Async IPv4/IPv6 CIDR Port & Subnet Scanner (banner grabbing, PTR lookup, CSV/JSON export).
- TLS/SSL Certificate Chain Inspector (SANs, expiry, cipher suite, PEM export, validation errors).
- Side-by-side/unified Text Diff & Merge (integrates with SFTP browser).
- Virtualized Hex Viewer for 4 GB+ files, JSON/YAML/Base64/Hash/JWT utilities, and optional `tshark` packet capture wrapper.

### Security, Portability & Enterprise
- **Split Storage:** Non-secret `sessions.yaml` (safe for Git sync) + encrypted `vault.oxv` (**Argon2id + AES-256-GCM** with header AAD, optional Windows DPAPI / Windows Hello unlock, idle & screen-lock auto-lock, memory zeroing, clipboard auto-clear).
- **External Secret Providers:** Built-in Vault, Windows Credential Manager, KeePassXC (`.kdbx` v4), and configurable external CLI hook (1Password, Bitwarden, HashiCorp Vault).
- **Zero Telemetry & Portable Mode:** No background network calls; drop a `portable.marker` file next to `OmniXterm.exe` to store all data in `./data/`.
- **Enterprise Customizer (`OmniXterm.Customizer`):** CLI generator for branded portable bundles with read-only preset sessions and enforced `policy.json` restrictions.

## Architecture & Requirements
- **OS:** Windows 10 (build 19041 / 2004+) or Windows 11 x64
- **SDK:** .NET 10 LTS SDK (`net10.0-windows10.0.19041.0` / `net10.0`)
- **License:** [Apache-2.0](LICENSE)
- **Structure:** Clean modular solution (`Contracts` -> `Core` / `Terminal.Core` -> `Protocols.*` / `Servers` / `Tools` -> `UI` / `Customizer`) enforced via `NetArchTest` and automated unit, headless Avalonia UI, Docker protocol integration, and FlaUI E2E tests.

```powershell
dotnet build OmniXterm.sln --configuration Release
dotnet test OmniXterm.sln --configuration Release
```