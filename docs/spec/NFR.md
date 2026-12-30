# Non-Functional Requirements (NFR) & Hardening Gates

Every metric below is a release blocker for milestone **M7** (`v1.0.0`) and MUST be verified by an automated test or benchmark script.

## 1. Performance & Resource Budgets (Windows 10 build 19041+ x64)
| Metric | Target Threshold | Verification Method |
| :--- | :--- | :--- |
| **Cold start (process spawn -> UI interactive)** | `< 1.2 s` on SSD | `OmniXterm.E2eTests` stopwatch check (ReadyToRun enabled) |
| **Idle memory (Working Set, 1 local tab)** | `< 75 MB` | Automated memory probe in `M7-02` |
| **Loaded memory (10 active SSH tabs)** | `< 180 MB` | Stress test against Docker OpenSSH |
| **VT100/xterm parser throughput** | `>= 150 MB/s` | `BenchmarkDotNet` on 50 MB realistic ANSI log stream |
| **Terminal UI responsiveness under flood** | `>= 60 FPS`, input latency `< 20 ms` | Frame coalescing (`16 ms`) + background parser channel |
| **Session tree load / fuzzy search (10k items)** | `< 200 ms` load / `< 30 ms` search | `OmniXterm.UnitTests` performance test |
| **SFTP localhost loopback transfer (256 MB)** | `>= 80 MB/s` (SSH.NET) | Docker SFTP integration benchmark |
| **Win32 Handle & Memory Leak Budget** | `0` net handle growth across 100 open/close cycles | `M7-02` stress test checking `Process.HandleCount` before/after GC |

## 2. Code Quality & Maintainability Gates
- **Zero Warnings:** `TreatWarningsAsErrors=true`, `Nullable=enable`, `AnalysisLevel=latest-recommended` in `Directory.Build.props`.
- **Zero Stubs:** `scripts/anti-stub-check.ps1` exits `0` (blocks `NotImplementedException`, `TODO`, `FIXME`, `HACK`, empty `catch {}`).
- **Formatting:** `dotnet format OmniXterm.sln --verify-no-changes` exits `0`.
- **File & Method Size:** every `.cs` file `<= 350` lines; every method `<= 50` lines (checked during Adversarial Review and M3/M4/M7 audits).
- **Architecture Enforcement (`NetArchTest`):**
  - `OmniXterm.Contracts` references ZERO external NuGet packages and ZERO sibling projects.
  - `OmniXterm.Core` and `OmniXterm.Terminal.Core` MUST NOT reference `Avalonia*` or `OmniXterm.UI`.
- **Test Coverage (`coverlet`):**
  - `>= 85%` line coverage for `OmniXterm.Core`, `OmniXterm.Terminal.Core`, and `OmniXterm.Protocols.Ssh`.
  - `>= 70%` line coverage for `OmniXterm.UI` ViewModels.

## 3. Security & Zero-Trust Audit (ADR-007)
- `SecurityCodeScan.VS2019` / Roslyn security analyzers report `0` High/Critical findings.
- **Zero Telemetry:** Codebase audit + runtime network monitor confirms `0` outbound connections initiated by OmniXterm on startup or idle without explicit user action.
- **Zero Secret Leakage:**
  - Automated test feeds synthetic secret markers (`OX_SECRET_CANARY_991`) into Vault, Macros, SSH auth, and Session Logger, then greps `sessions.yaml`, `tunnels.yaml`, and all Serilog/session `.log` files asserting `0` matches.
- **Windows 10 Compatibility:**
  - Zero unhandled `EntryPointNotFoundException` or `COMException` on Windows 10 22H2 (build 19045).
