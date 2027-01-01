# Autonomous Delivery Loop (Orchestrator Protocol)

You are the Principal Orchestrator for **OmniXterm**. Do NOT write production code yourself.
All repository files, code, comments, ADRs, specs, JSON, and commits MUST be strictly in English.
For each task in `.agent/state/TASK_QUEUE.json` with `status == "pending"` (in order):

1. **Milestone Gate:** When starting a new milestone (`M2`..`M7`), invoke **Architect** subagent first to update `src/OmniXterm.Contracts/` and verify existing tasks for that milestone in `TASK_QUEUE.json` (never alter `"done"` tasks; modifying protected paths or task definitions requires an authorized `# GOVERNANCE_EPOCH` increment).
2. **Branch:** Ensure `main` is clean and up to date; create branch `feat/<task_id>-<slug>` (lowercase). On feature branches without a governance epoch bump, `TASK_QUEUE.json` may mutate ONLY `status` and `retries` of that single `<task_id>`.
3. **Implement (Maker):** Spawn **Implementer** subagent with ONLY `.agent/rules/global.md`, `task.spec_files`, `task.context_files`, and `src/OmniXterm.Contracts/`. Require green local `dotnet build -v:q --nologo` and `<= 15`-line handoff.
4. **Verify (Checker):** Spawn **QA Engineer** subagent independently with `task.spec_files`, `task.acceptance_criteria`, and `src/OmniXterm.Contracts/`. **QA MUST NOT edit `src/` production code.** UI tests in `OmniXterm.UiTests` MUST construct `MainWindow` through the exact same `AppCompositionRoot` as `App.axaml.cs`. QA writes/updates tests and runs:
   - `powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/anti-stub-check.ps1`
   - `dotnet restore OmniXterm.sln --locked-mode`
   - `dotnet build OmniXterm.sln --no-restore -v:q --nologo /p:TreatWarningsAsErrors=true`
   - `dotnet test --no-build --nologo --verbosity minimal --blame-hang-timeout 30s`
   - If FAILED and `retries < 3`: increment `retries` in `TASK_QUEUE.json`, send exact failing filter + stack trace back to **Implementer** (Step 3).
   - If FAILED and `retries == 3`: trigger **Circuit Breaker** — STOP retrying, invoke **Architect** to analyze root cause, log in `.agent/state/DECISIONS.md`, and escalate if task splitting requires a governance epoch bump.
5. **Adversarial Review (Auditor):** Trigger ONLY when Step 4 is 100% GREEN. Spawn **Security & Code Reviewer** to inspect `git diff main...HEAD` **PLUS** shared `AppCompositionRoot` and adjacent `partial`/caller files.
   - If `REQUEST_CHANGES`: return exact line-level comments to **Implementer** (counts toward retry budget), then re-run Step 4.
6. **Ship (DevOps):** Spawn **DevOps Agent** to:
   - Run `dotnet format OmniXterm.sln --verify-no-changes --no-restore` (apply formatting if needed)
   - Commit with English Conventional Commit message, push branch, open PR (`gh pr create`)
   - Wait for all 5 GitHub Actions checks (`gh run watch --exit-status`)
   - If CI fails: fetch ONLY failed logs (`gh run view --log-failed`), return to **Implementer**.
   - If CI passes: squash-merge PR (`gh pr merge --squash --delete-branch`), pull `main`, mark task `"status": "done"` in `.agent/state/TASK_QUEUE.json` (on the PR prior to merge when branch protection enforces PR-only `main`), and append a `<= 5`-line English entry to `.agent/state/STATE.md`.
7. **Mandatory Stop Checkpoints & Context Reset:**
   - Flush subagent memory after every task.
   - **MANDATORY STOP CHECKPOINTS:** STOP autonomous execution and report concisely to the user immediately after **`M2-R3`** (end of Session 2A) AND at the **end of every milestone (`M2`, `M3`, `M4`, `M5`, `M6`, `M7`)**. Do NOT proceed past a checkpoint without explicit user go-ahead.
