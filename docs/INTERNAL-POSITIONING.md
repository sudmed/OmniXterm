# OmniXterm Internal Positioning & Clean-Room Guidelines

> **Internal Engineering Document — Do Not Reuse Competitor Trademarks in Public Copy.**

## 1. Product Positioning
**OmniXterm** is a native, Apache-2.0, zero-telemetry Windows 10/11 desktop workstation combining:
- A GPU-accelerated Skia VT100/xterm-256/TrueColor terminal emulator (zero Chromium/WebView2 bloat).
- A Git-friendly split-storage session manager (`sessions.yaml` + Argon2id/AES-256-GCM `vault.oxv`) with live `~/.ssh/config` sync and safe-by-default importers.
- A ref-counted multiplexed SSH/SFTP/SCP engine, SSH Tunnel Manager, Multi-Execution safety engine, YAML Macro engine, and opt-in agentless Host Health / Fleet Summary.
- Native Windows 10 ConPTY, RDP (`mstscax.dll`), VNC, Serial/COM, managed X11 sidecar, safe-by-default local network servers, and DevOps/network utilities.

## 2. Target Audience & Core Differentiators
- **Primary Personas:** DevOps Engineers, SREs, Platform Engineers, Network Engineers, and Enterprise Windows Administrators working in hybrid/air-gapped environments.
- **Key Differentiators:**
  1. **Permissive Clean-Room Apache-2.0 License:** Transparent source, corporate-friendly licensing, zero GPL/AGPL contamination.
  2. **Security-by-Default:** Zero telemetry, NLA-on/redirects-off RDP, loopback/read-only built-in servers, virtual one-time SFTP credentials, `ProxyCommand` SHA-256 consent (`local-trust.json`), `Match exec` never executed, encrypted ephemeral disk scrollback (`*.oxsb`), and audited `BouncyCastle` + `YamlDotNet` + `SSH.NET` dependencies.
  3. **Git-Native Automation:** Human-readable `sessions.yaml`, `tunnels.yaml`, and YAML `expect/send_secret` macros that version cleanly alongside infrastructure-as-code repositories.
  4. **Native Windows 10 Performance:** `.NET 10 LTS` + ReadyToRun + Skia GPU targeting `< 1.2s` cold start and `< 75 MB` idle working set.

## 3. Clean-Room & Trademark Hygiene Rules
1. **License Purity:** Every source file and dependency MUST be compatible with `Apache-2.0`. Zero GPL/AGPL source adaptation or reverse engineering of proprietary binaries.
2. **Public Copy & UI Strings:** Public `README.md`, `README.ru.md`, application UI labels, dialogs, and source comments MUST NOT mention reference competitor brand names.
   - For the INI-based legacy session import format, ALWAYS use the neutral label: **`"MXT Sessions (*.mxtsessions)"`**.
3. **Synthetic Fixtures Only:** All test fixtures under `tests/fixtures/import/` MUST be clean-room synthetic data using RFC 5737 `TEST-NET-1` (`192.0.2.x`) addresses and fictional usernames/hosts.
