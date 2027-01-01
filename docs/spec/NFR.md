# Non-Functional Requirements (NFR) & Hardening Gates

Every metric below is a release blocker for milestone **M7** (`v1.0.0`) and MUST be verified by an automated test or benchmark script.

## 1. Performance & Resource Budgets (Windows 10 build 19041+ x64)
| Metric | Target Threshold | Verification Method |
| :--- | :--- | :--- |
| **Cold start (process spawn -> UI interactive)** | `< 1.2 s` on SSD | `OmniXterm.E2eTests` & `scripts/measure-nfr-baseline.ps1` (ReadyToRun enabled) |
| **Idle memory (Working Set, 1 local tab)** | `< 75 MB` | `scripts/measure-nfr-baseline.ps1` (Win32 Job Object managed probe) in `M7-02` |
| **Loaded memory (10 active SSH tabs)** | `< 180 MB` | Stress test against Docker OpenSSH |
| **VT100/xterm parser throughput** | `>= 150 MB/s` | Benchmark on 50 MB realistic ANSI log stream |
| **Terminal UI responsiveness under flood** | `>= 60 FPS`, input latency `< 20 ms` | Frame coalescing (`16 ms`) + `DEC ?2026` + background parser channel |
| **Session tree load / fuzzy search (10k items)** | `< 200 ms` load / `< 30 ms` search | `OmniXterm.UnitTests` performance test (`YamlDotNet 18.1.2`, 32 MiB cap) |
| **SFTP localhost loopback transfer (256 MB)** | `>= 80 MB/s` (`SSH.NET 2026.0.1`) | Docker SFTP integration benchmark |
| **Win32 Handle & Memory Leak Budget** | `0` net handle growth across 100 open/close cycles | `M7-02` stress test checking `Process.HandleCount` before/after GC |

## 2. Code Quality & Maintainability Gates
- **Toolchain & Supply Chain (ADR-008):** `.NET 10 LTS` (`global.json` `10.0.100`, `latestFeature`), `nuget.config` restricted strictly to `nuget.org`, `RestorePackagesWithLockFile=true` (`packages.lock.json`), `NuGetAudit=true` (`moderate`, `all`).
- **Zero Warnings:** `TreatWarningsAsErrors=true`, `Nullable=enable`, `AnalysisLevel=latest`, `AnalysisModeSecurity=All` (non-test projects), `AvaloniaUseCompiledBindingsByDefault=true` in `Directory.Build.props`.
- **Zero Stubs:** `scripts/anti-stub-check.ps1` exits `0` (blocks `NotImplementedException`, `TODO`, `FIXME`, `HACK`, empty `catch {}`).
- **Formatting:** `dotnet format OmniXterm.sln --verify-no-changes --no-restore` exits `0`.
- **File & Method Size:** soft maintainability limit of `<= 350` LOC per `.cs` file and `<= 50` LOC per method (up to `450` LOC allowed for cohesive state machines/parsers when logged in `.agent/state/DECISIONS.md`).
- **Architecture Enforcement (`NetArchTest` + P/Invoke Boundary):**
  - `OmniXterm.Contracts` references ZERO external NuGet packages and ZERO sibling projects.
  - `OmniXterm.Core`, `OmniXterm.Terminal.Core`, and `OmniXterm.Protocols.Ssh` target pure `net10.0` and MUST NOT reference `Avalonia*` or `OmniXterm.UI`.
  - `OmniXterm.Core` contains ZERO Win32 P/Invokes after `M2-R3` (`CorePInvokeBoundaryTests.cs`).
  - `OmniXterm.UiTests` constructs `MainWindow` through the exact same `AppCompositionRoot` used by `App.axaml.cs`.
- **Test Coverage (`coverlet.collector` `6.0.4`):**
  - `>= 85%` line coverage for `OmniXterm.Core`, `OmniXterm.Terminal.Core`, and `OmniXterm.Protocols.Ssh`.
  - `>= 70%` line coverage for `OmniXterm.UI` ViewModels.

## 3. Security & Zero-Trust Audit (ADR-007 / ADR-008)
- Roslyn `AnalysisModeSecurity=All` reports `0` warnings/errors on `src/` (with `CA5392` temporary `suggestion` until `M2-R3`, flipped to `error` in `M7-02`).
- Zero `#pragma warning disable` or `SuppressMessage` targeting `Security` or `CA5*` in C# diffs (enforced by CI `Pipeline & Governance Guard`).
- **Zero Telemetry:** Codebase audit + runtime network monitor confirms `0` outbound connections initiated by OmniXterm on startup or idle without explicit user action.
- **Zero Secret Leakage:**
  - Automated test feeds synthetic secret markers (`OX_SECRET_CANARY_991`) into Vault, Macros, SSH auth, and Session Logger, then greps `sessions.yaml`, `tunnels.yaml`, and all Serilog/session `.log` files asserting `0` matches.
  - Disk scrollback (`*.oxsb`) is Brotli-compressed and block-encrypted with an ephemeral RAM-only `AES-256-GCM` key.
- **Windows 10 Compatibility:**
  - Zero unhandled `EntryPointNotFoundException` or `COMException` on Windows 10 22H2 (build 19045).
