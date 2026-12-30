# Autonomous Delivery Loop (Orchestrator Protocol)

For each task in `.agent/state/TASK_QUEUE.json` with `status == "pending"` (in order):

1. **Milestone Gate:** If starting a new milestone (`M1`..`M7`), invoke **Architect** subagent first to update `src/OmniXterm.Contracts/` and split the milestone into atomic tasks in `TASK_QUEUE.json`.
2. **Branch:** Create git branch `feat/<task_id>-<slug>` from up-to-date `main`.
3. **Implement (Maker):** Spawn **Implementer** subagent with ONLY `task.spec_files`, `task.context_files`, and `OmniXterm.Contracts`. Require green local build.
4. **Verify (Checker):** Spawn **QA Engineer** subagent independently with `task.spec_files` and `acceptance_criteria`. QA writes tests, runs `scripts/anti-stub-check.ps1`, `dotnet build`, and `dotnet test`.
   - If FAILED and `retries < 3`: increment `retries`, send exact failure output back to **Implementer** (Step 3).
   - If FAILED and `retries == 3`: STOP loop on this task, invoke **Architect** to split the task into 2 smaller tasks, log root cause in `.agent/state/DECISIONS.md`.
5. **Adversarial Review (Auditor):** Only when Step 4 is 100% GREEN, spawn **Security & Code Reviewer** with `git diff main...HEAD` ONLY.
   - If `REQUEST_CHANGES`: return review comments to **Implementer** (counts toward retry budget), re-run Step 4.
6. **Ship (DevOps):** Spawn **DevOps Agent** to:
   - Run `dotnet format`
   - Commit with Conventional Commit message, push branch, open PR (`gh pr create`)
   - Wait for GitHub Actions (`gh run watch --exit-status`)
   - If CI fails: fetch ONLY failed logs (`gh run view --log-failed`), return to **Implementer**.
   - If CI passes: squash-merge PR, update `TASK_QUEUE.json` (`status: "done"`) and append 5-line summary to `.agent/state/STATE.md`.
7. **Reset Context:** Flush subagent memory and proceed to next pending task.
