# OmniXterm Autonomous Engineering Rules

## Workspace Boundary
1. The sole project workspace directory is `C:\Projects\OmniXterm`.
2. Reading, listing, or modifying any path outside `C:\Projects\OmniXterm` without explicit manual user confirmation is strictly forbidden.

## Language & Clean-Room IP Policy
1. ALL repository files, source code, comments, ADRs, FR/NFR specs, prompts, JSON, and commit messages MUST be strictly in **English**.
2. **Apache-2.0 Clean-Room Only:** Zero GPL/AGPL code adaptation. Never mention any reference competitor's brand name in public `README.md`, `README.ru.md`, UI strings, or code comments (use `"MXT Sessions (*.mxtsessions)"`).

## Target Platform & Toolchain
- Primary OS: Windows 10 (build 19041+) and Windows 11 x64.
- SDK & TFMs: `.NET 10 LTS` (`global.json` pinned to `10.0.100`, `rollForward: "latestFeature"`), `net10.0-windows10.0.19041.0` (Windows/UI/Local/Remote projects) and pure `net10.0` (`Contracts`, `Core`, `Terminal.Core`, `Protocols.Ssh`, `IntegrationTests`).
- Supply Chain: `nuget.config` restricted strictly to official `nuget.org` with `packageSourceMapping`, `RestorePackagesWithLockFile=true` (`packages.lock.json`), `NuGetAudit=true` (`moderate`, `all`), `Avalonia 11.3.24` with compiled bindings enabled by default.
- UI MUST NOT rely on Windows 11-only APIs (Mica/Backdrop are optional fallbacks only; dark titlebar uses Win32 `DwmSetWindowAttribute` with `DWMWA_USE_IMMERSIVE_DARK_MODE = 20`).

## Hard Constraints (Zero Tolerance)
1. NEVER write `NotImplementedException`, `TODO`, `FIXME`, `HACK`, empty `catch {}`, or mock stubs in production code (`src/`).
2. NEVER weaken, skip (`[Fact(Skip=...)]`), or delete failing tests to make CI green. Fix the root cause.
3. NEVER add `#pragma warning disable` or `SuppressMessage` targeting `Security` or `CA5*` in C# files, and NEVER add analyzer/warning bypass tags to `*.csproj`.
4. NEVER commit secrets, private keys, credentials, `*.oxv*`, `*.oxsb`, or `local-trust.json`. All Docker test credentials must be ephemeral or marked `TEST_ONLY` inside `tests/docker/`.
5. Soft size limit: keep `.cs` files `<= 350` LOC and methods `<= 50` LOC (up to `450` LOC permitted for cohesive state-machines or parsers when justified in `.agent/state/DECISIONS.md`).
6. Architecture & Wiring boundaries:
   - `OmniXterm.Contracts` has 0 external dependencies and 0 project references.
   - `OmniXterm.Core`, `OmniXterm.Terminal.Core`, and `OmniXterm.Protocols.Ssh` target pure `net10.0` and MUST NOT reference `Avalonia` or Win32 UI assemblies (`Core` has 0 Win32 P/Invokes after `M2-R3`).
   - `OmniXterm.UiTests` MUST construct `MainWindow` through the exact same `AppCompositionRoot` used by `App.axaml.cs`.
7. Zero telemetry: no background phone-home requests, no automatic update checks by default.
8. Protected governance paths (`ci-release.yml`, `Directory.Build.*`, `Directory.Packages.props`, `*/packages.lock.json`, `global.json`, `nuget.config`, `.editorconfig`, `LICENSE`, `GEMINI.md`, `scripts/**`, `.agent/rules/**`, `.agent/prompts/**`, `.agent/workflows/**`, `tests/docker/**`, policy test files) require a strict `# GOVERNANCE_EPOCH: N -> N+1` increment.

## Token Economy & Verification Protocol
1. Read ONLY files listed in the current task's `spec_files`, `context_files`, and `src/OmniXterm.Contracts/`. Do NOT scan unrelated folders.
2. Always use quiet CLI output:
   - Restore: `dotnet restore OmniXterm.sln --locked-mode`
   - Build: `dotnet build OmniXterm.sln --no-restore -v:q --nologo`
   - Test: `dotnet test --no-build --nologo --verbosity minimal --blame-hang-timeout 30s`
3. Deterministic gates MUST pass (exit code 0) BEFORE invoking `Reviewer`: `powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/anti-stub-check.ps1`, `dotnet build`, `dotnet test`.
4. When debugging a test failure, run ONLY the failing test via `--filter "FullyQualifiedName~<TestName>"` and state a 3-line Root Cause Hypothesis before editing code.
5. Keep handoff reports strictly under 15 lines (Changed files, Commands run + exit codes, Open risks).
6. Reviewer MUST inspect `git diff main...HEAD` PLUS shared `AppCompositionRoot` and adjacent `partial`/caller files.
7. Mandatory orchestrator stop checkpoints: STOP immediately after `M2-R3` and at the end of every milestone (`M2`..`M7`).

## Project Overrides (OmniXterm Autonomous Mode)
These rules apply strictly within `C:\Projects\OmniXterm`:
1. **Autonomy over unnecessary questions:** For minor ambiguities within `docs/spec/`, choose the pragmatic KISS option, record a one-line decision in `.agent/state/DECISIONS.md`, and continue. Escalate to the user only when retry budget (3 attempts) is exhausted, a real external blocker occurs, or a mandatory stop checkpoint (`M2-R3`, end of `M2`..`M7`) is reached.
2. **Local truth first:** `Directory.Packages.props`, `src/OmniXterm.Contracts/`, `docs/adr/`, and the local `.NET 10 SDK` are the primary sources of truth. Use web search only if a local build/test error cannot be resolved from local files and `--help`.
3. **Git over manual backups inside sandbox:** Within `C:\Projects\OmniXterm` on feature branches `feat/*`, recreating the Docker test harness (`docker compose -f tests/docker/docker-compose.test.yml down -v`), cleaning build/test output folders (`artifacts/`, `TestResults/`, `e2e-run/`), committing, pushing `feat/*`, creating PRs, and squash-merging after green CI are permitted. Hard prohibitions against `git push --force`, direct pushes to `main`, and any operation outside `C:\Projects\OmniXterm` remain absolute.
