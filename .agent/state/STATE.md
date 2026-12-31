# OmniXterm Delivery State

- **Project:** OmniXterm (Windows 10 build 19041+ / Windows 11 x64)
- **Current Milestone:** M1 (M0 completed)
- **Active Task:** none
- **Last Completed Task:** M1-03b
- **Last Green Main Commit:** `6fc21eb` (+ M1-03b PR merge)
- **Known Risks / Blockers:** none

## Completed Task Log
<!-- DevOps agent appends <= 5 lines per merged PR below -->
- **M0-01** (`feat/m0-01-bootstrap-solution`): Bootstrapped `OmniXterm.sln` (`net9.0-windows10.0.19041.0`, CPM, `TreatWarningsAsErrors=true`, `Nullable=enable`), zero-dependency `OmniXterm.Contracts`, `Core`, `Terminal.Core`, and Avalonia Win10 shell with DWM dark titlebar (`DWMWA_USE_IMMERSIVE_DARK_MODE=20`). Hardened `scripts/anti-stub-check.ps1` and added NetArchTest layer-boundary + unit/headless UI tests.
- **M0-02** (`feat/m0-02-docker-ci-e2e`): Added Docker protocol test harness (`OpenSSH`, `vsftpd`, `telnetd`, `tigervnc`, `nginx` with healthchecks), GitHub Actions CI/CD workflow (`.github/workflows/ci-release.yml`), and portable packaging script (`scripts/build-release.ps1`). Implemented `OmniXterm.IntegrationTests` (Docker protocol & security checks) and `OmniXterm.E2eTests` (portable launch, window render, clean exit with 0 crash dumps), plus CI/harness policy unit tests.
- **M1-01** (`feat/m1-01-terminal-contracts`): Defined zero-dependency M1 contracts in `OmniXterm.Contracts` (`ITerminalParser`, `IScreenBuffer`, `IPtySession`, `ITerminalHighlightEngine`, `ISplitLayoutNode`, `ILocalShellDetector`, and terminal cell/mode/search/view models). Added contract verification unit tests in `TerminalAndLayoutContractsTests.cs` and recorded architectural decisions in `.agent/state/DECISIONS.md`.
- **M1-02** (`feat/m1-02-vt-parser`): Implemented `Span<byte>` Paul Williams VT500/DEC ANSI parser in `OmniXterm.Terminal.Core/Parsing` with CSI, SGR 16/256/24-bit TrueColor, alt screen, bracketed paste, mouse SGR 1006, OSC 7/8/52, UTF-8 streaming, and DEC special graphics. Verified with unit, spec, 10k+ malformed stream fuzzing (0 unhandled exceptions), and 50 MB ANSI benchmark (~284–375 MB/s, 0 B alloc).
- **M1-03a** (`feat/m1-03a-screenbuffer-scrollback-search`): Implemented `TerminalScreenBuffer` (ring-buffer viewport, reflow/resize, primary/alt screens), lock-synchronized `ScrollbackStore` (10k–1M tiered hot ring + compressed rolling `DiskSpillFile` with LRU cache and zeroed pooled buffers), and incremental Plain/Regex `TerminalSearchEngine` with ReDoS timeout protection. Verified with unit, concurrency, VT-pipeline, and spill regression tests (`M1-03` split via Circuit Breaker; `M1-03b` highlighting queued next).
- **M1-03b** (`feat/m1-03b-syntax-highlighter`): Implemented `RegexTerminalHighlightEngine` in `OmniXterm.Terminal.Core/Highlighting` decoupled from `IScreenBuffer` and parser hot path. Includes built-in Linux syslog, IPv4/IPv6/CIDR/MAC (excluding HH:MM:SS timestamps), UUID, HTTP status, log levels, and Cisco CLI rules plus custom regex rules with lock-free snapshot evaluation, ReDoS timeout isolation, and priority-safe span truncation. Verified with unit and QA stress tests.
