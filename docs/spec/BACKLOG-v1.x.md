# OmniXterm Post-v1.0 Backlog (`v1.x`)

The following capabilities are explicitly deferred past the `v1.0.0` (`M7-03`) release to preserve focus, Apache-2.0 clean-room discipline, and stability on Windows 10/11 x64. They MUST NOT be implemented as half-finished stubs in `M2`..`M7`.

| Capability | Target Window | Rationale & Notes |
| :--- | :--- | :--- |
| **Mosh (Mobile Shell)** | `v1.1` | Requires UDP SSP state-sync protocol and Windows client transport bridge; SSH auto-reconnect covers core `v1.0` needs. |
| **XDMCP** | `v1.1` | Legacy X11 display manager control protocol; SSH X11 forwarding via managed sidecar (FR-06) covers modern workflows. |
| **GSSAPI / Kerberos SSH Auth** | `v1.1` | Requires Windows SSPI (`secur32.dll`) delegation and enterprise KDC test harness; Ed25519/ECDSA/Agent/2FA cover `v1.0`. |
| **Sixel Graphics** | `v1.2` | Inline bitmap rendering inside Skia `TerminalControl`; deferred until after Avalonia/Skia 3 review gate (`M5-01`). |
| **Kitty Keyboard Protocol** | `v1.2` | Extended CSI u key disambiguation mode; standard xterm/VT100 + SGR 1006 + DEC `?2026` cover `v1.0`. |
| **MCP (Model Context Protocol)** | `v1.2` | Optional local, explicitly consented MCP server/tool bridge for AI-assisted ops workflows with strict read-only/approval policies. |
| **Encrypted Cloud Sync** | `v1.3` | Opt-in end-to-end encrypted sync for `sessions.yaml` and `vault.oxv`; Git-backed `sessions.yaml` + portable mode cover `v1.0` offline-first workflows. |
| **KeePass KDBX 3.1 Legacy Reader** | `v1.1` | `v1.0` supports modern KDBX v4 (`M2-03` / `M2-R1`); legacy KDBX 3.1 (`AES-CBC` + `Salsa20`) deferred unless demanded. |
