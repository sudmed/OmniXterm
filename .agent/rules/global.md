# OmniXterm Autonomous Engineering Rules

## Workspace Boundary
1. Единственная рабочая директория проекта: `C:\Projects\OmniXterm`.
2. Запрещено читать, просматривать списки файлов или изменять любые пути за пределами `C:\Projects\OmniXterm` без предварительного ручного подтверждения пользователя.

## Hard Constraints (Zero Tolerance)
1. NEVER write `NotImplementedException`, `TODO`, `FIXME`, empty `catch {}`, or mock stubs in production code (`src/`).
2. NEVER weaken, skip (`[Fact(Skip=...)]`), or delete failing tests to make CI green. Fix the root cause.
3. NEVER commit secrets, private keys, or credentials. All test keys must be generated ephemerally or marked `TEST_ONLY` inside `tests/docker/`.
4. Keep every `.cs` file <= 350 lines and every method <= 50 lines.
5. `OmniXterm.Core` and `OmniXterm.Terminal.Core` MUST NOT reference `Avalonia` or Win32 UI assemblies.

## Token Economy Protocol
1. Read ONLY files listed in the current task's `context_files` plus `OmniXterm.Contracts`. Do NOT scan unrelated folders.
2. Always use quiet CLI output:
   - Build: `dotnet build -v:q --nologo`
   - Test: `dotnet test --nologo --verbosity minimal`
3. When debugging a test failure, run ONLY the failing test via `--filter` and state a 3-line Root Cause Hypothesis before editing code.
4. Keep handoff reports strictly under 15 lines (Changed files, Commands run + exit codes, Open risks).
