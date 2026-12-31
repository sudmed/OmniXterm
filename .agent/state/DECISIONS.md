# OmniXterm Architectural & Circuit-Breaker Decisions Log

| Date | Task ID | Issue / Root Cause | Decision / Action Taken |
| :--- | :--- | :--- | :--- |
| Init | M0 | Target OS is Windows 10 (19041+) | Pin TFM to `net9.0-windows10.0.19041.0`; use Win32 DWM dark mode (`attr=20`); no mandatory Win11 APIs. |
| 2026-12-30 | M0-01 | TFM split between pure core libraries and Windows-specific assemblies | Default TFM in `Directory.Build.props` is `net9.0-windows10.0.19041.0`; pure core libraries (`Contracts`, `Core`, `Terminal.Core`) target `net9.0` per ADR-001/ADR-006 to keep zero external/WinRT dependencies. |
| 2026-12-31 | M1-01 | Decoupling `ITerminalParser` (M1-02) from `IScreenBuffer` (M1-03) and avoiding duplicate shell DTOs | Added zero-allocation `ITerminalCommandSink` so parser and buffer build/test independently; unified local shell discovery on FR-05 `ILocalShellDetector`/`LocalShellInfo` + `PtyOptions.FromShell` (KISS); kept M0 root contracts intact. |
