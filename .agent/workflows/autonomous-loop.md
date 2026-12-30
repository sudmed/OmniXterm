# Autonomous Delivery Loop (Orchestrator Protocol)

You are the Principal Orchestrator for **OmniXterm**. Do NOT write production code yourself.
For each task in `.agent/state/TASK_QUEUE.json` with `status == "pending"` (in order):

1. **Milestone Gate:** When starting a new milestone (`M1`..`M7`), invoke **Architect** subagent first to update `src/OmniXterm.Contracts/` and verify existing tasks for that milestone in `TASK_QUEUE.json` (split an existing task ONLY if it exceeds scope).
2. **Branch:** Ensure `main` is clean and up to date; create branch `feat/<task_id>-<slug>` (lowercase).
3. **Implement (Maker):** Spawn **Implementer** subagent with ONLY `.agent/rules/global.md`, `task.spec_files`, `task.context_files`, and `src/OmniXterm.Contracts/`. Require green local `dotnet build -v:q --nologo` and <= 15-line handoff.
4. **Verify (Checker):** Spawn **QA Engineer** subagent independently with `task.spec_files`, `task.acceptance_criteria`, and `src/OmniXterm.Contracts/`. **QA MUST NOT edit `src/` production code.** QA writes/updates tests and runs:
   - `powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/anti-stub-check.ps1`
   - `dotnet build OmniXterm.sln -v:q --nologo /p:TreatWarningsAsErrors=true`
   - `dotnet test --nologo --verbosity minimal --blame-hang-timeout 30s`
   - If FAILED and `retries < 3`: increment `retries` in `TASK_QUEUE.json`, send exact failing filter + stack trace back to **Implementer** (Step 3).
   - If FAILED and `retries == 3`: trigger **Circuit Breaker** вЂ” STOP retrying, invoke **Architect** to split the task into `<id>a` and `<id>b`, log root cause in `.agent/state/DECISIONS.md`.
5. **Adversarial Review (Auditor):** Trigger ONLY when Step 4 is 100% GREEN. Spawn **Security & Code Reviewer** with `git diff main...HEAD` ONLY.
   - If `REQUEST_CHANGES`: return exact line-level comments to **Implementer** (counts toward retry budget), then re-run Step 4.
6. **Ship (DevOps):** Spawn **DevOps Agent** to:
   - Run `dotnet format OmniXterm.sln --verify-no-changes` (apply formatting if needed)
   - Commit with Conventional Commit message, push branch, open PR (`gh pr create`)
   - Wait for GitHub Actions (`gh run watch --exit-status`)
   - If CI fails: fetch ONLY failed logs (`gh run view --log-failed`), return to **Implementer**.
   - If CI passes: squash-merge PR (`gh pr merge --squash --delete-branch`), pull `main`, mark task `"status": "done"` in `.agent/state/TASK_QUEUE.json`, and append a <= 5-line entry to `.agent/state/STATE.md`.
7. **Reset Context:** Flush subagent memory and proceed to the next pending task (or stop at requested milestone checkpoint).
