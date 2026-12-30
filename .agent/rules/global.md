# OmniXterm Autonomous Engineering Rules

## Workspace Boundary
1. Единственная рабочая директория проекта: `C:\Projects\OmniXterm`.
2. Запрещено читать, просматривать списки файлов или изменять любые пути за пределами `C:\Projects\OmniXterm` без предварительного ручного подтверждения пользователя.

## Target Platform
- Primary OS: Windows 10 (build 19041+) and Windows 11 x64.
- Target Framework: `net9.0-windows10.0.19041.0` (Windows-specific projects) / `net9.0` (pure core libraries).
- UI MUST NOT rely on Windows 11-only APIs (Mica/Backdrop are optional fallbacks only; dark titlebar uses Win32 `DwmSetWindowAttribute` with `DWMWA_USE_IMMERSIVE_DARK_MODE = 20`).

## Hard Constraints (Zero Tolerance)
1. NEVER write `NotImplementedException`, `TODO`, `FIXME`, `HACK`, empty `catch {}`, or mock stubs in production code (`src/`).
2. NEVER weaken, skip (`[Fact(Skip=...)]`), or delete failing tests to make CI green. Fix the root cause.
3. NEVER commit secrets, private keys, or credentials. All test keys must be generated ephemerally or marked `TEST_ONLY` inside `tests/docker/`.
4. Keep every `.cs` file <= 350 lines and every method <= 50 lines. Decompose early.
5. Architecture boundaries: `OmniXterm.Contracts` has 0 external dependencies; `OmniXterm.Core` and `OmniXterm.Terminal.Core` MUST NOT reference `Avalonia` or Win32 UI assemblies.
6. Zero telemetry: no background phone-home requests, no automatic update checks by default.

## Token Economy Protocol
1. Read ONLY files listed in the current task's `spec_files`, `context_files`, and `src/OmniXterm.Contracts/`. Do NOT scan unrelated folders.
2. Always use quiet CLI output:
   - Build: `dotnet build -v:q --nologo`
   - Test: `dotnet test --nologo --verbosity minimal --blame-hang-timeout 30s`
3. Deterministic gates MUST pass (exit code 0) BEFORE invoking `Reviewer`: `powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/anti-stub-check.ps1`, `dotnet build`, `dotnet test`.
4. When debugging a test failure, run ONLY the failing test via `--filter "FullyQualifiedName~<TestName>"` and state a 3-line Root Cause Hypothesis before editing code.
5. Keep handoff reports strictly under 15 lines (Changed files, Commands run + exit codes, Open risks).
6. Reviewer reads ONLY `git diff main...HEAD` (never full repository scans).

## Project Overrides (OmniXterm Autonomous Mode)
Эти правила уточняют и переопределяют глобальный `~/.gemini/GEMINI.md` строго в рамках проекта `C:\Projects\OmniXterm`:
1. **Автономность вместо вопросов:** при мелких неоднозначностях в рамках спецификации (`docs/spec/`) НЕ останавливай работу вопросами к пользователю — прими прагматичное решение по KISS, зафиксируй допущение одной строкой в `.agent/state/DECISIONS.md` и продолжай цикл. Запрос к пользователю допустим только при исчерпании лимита ретраев (3 попытки) или при реальном внешнем блокере.
2. **Локальный приоритет над веб-поиском:** источник истины по API и версиям — `Directory.Packages.props`, `src/OmniXterm.Contracts/` и локальный `.NET SDK`. Запускать веб-поиск разрешено только если локальная сборка/тесты упали на неизвестной ошибке, которую не удалось решить проверкой локальных файлов и `--help`.
3. **Git вместо ручных бэкапов внутри песочницы:** внутри `C:\Projects\OmniXterm` и рабочих веток `feat/*` разрешено без создания `.bak`-копий и без ожидания подтверждения:
   - пересоздавать тестовый Docker-стенд (`docker compose -f tests/docker/docker-compose.test.yml down -v`);
   - очищать временные папки сборки и тестов (`artifacts/`, `TestResults/`, `e2e-run/`);
   - выполнять `git commit`, `git push origin feat/*`, `gh pr create` и squash-merge PR после зеленого GitHub Actions.
   Жесткий запрет на `git push --force`, прямой пуш в `main` и любые операции за пределами `C:\Projects\OmniXterm` сохраняется в полном объеме.
4. **Язык и экономия токенов:** код, коммиты, `STATE.md`, `DECISIONS.md` и служебные handoff-отчеты между субагентами пиши на английском; итоговые сводки и вопросы пользователю — на русском.
