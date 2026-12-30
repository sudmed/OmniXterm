# OmniXterm Delivery State

- **Project:** OmniXterm (Windows 10 build 19041+ / Windows 11 x64)
- **Current Milestone:** M0
- **Active Task:** none
- **Last Completed Task:** M0-01
- **Last Green Main Commit:** pending-merge
- **Known Risks / Blockers:** none

## Completed Task Log
<!-- DevOps agent appends <= 5 lines per merged PR below -->
- **M0-01** (`feat/m0-01-bootstrap-solution`): Bootstrapped `OmniXterm.sln` (`net9.0-windows10.0.19041.0`, CPM, `TreatWarningsAsErrors=true`, `Nullable=enable`), zero-dependency `OmniXterm.Contracts`, `Core`, `Terminal.Core`, and Avalonia Win10 shell with DWM dark titlebar (`DWMWA_USE_IMMERSIVE_DARK_MODE=20`). Hardened `scripts/anti-stub-check.ps1` and added NetArchTest layer-boundary + unit/headless UI tests.
