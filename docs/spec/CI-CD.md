# CI/CD, Docker Protocol Harness, Release Packaging & Final E2E

## 1. Docker Protocol Test Harness (`tests/docker/docker-compose.test.yml`)
Provides deterministic, reproducible local & CI protocol servers with **zero external internet dependencies during test runs**:
1. **`openssh-target`** (port `2222`): OpenSSH 9.x accepting:
   - Password auth (`testuser` / `TEST_ONLY_pass123`)
   - Ephemeral test Ed25519 key (generated at container startup, marked `TEST_ONLY`)
   - SFTP subsystem enabled with writable `/home/testuser/upload`
   - Keyboard-interactive / PAM enabled
   - TCP forwarding (`AllowTcpForwarding yes`) & X11 forwarding enabled
2. **`openssh-bastion`** (port `2223`): Second OpenSSH container on the same Docker network to verify 2-hop `ProxyJump` (`Client -> bastion -> target`).
3. **`nginx-internal`** (internal port `80`, NOT exposed on host): Target service reachable ONLY via SSH Local (`-L`) or Dynamic SOCKS5 (`-D`) tunnel through `openssh-target`.
4. **`vsftpd`** (port `2121` + passive `21100-21110`): FTP & explicit FTPS test server.
5. **`telnetd`** (port `2323`): Telnet server for IAC negotiation and `expect/send_secret` macro integration tests.
6. **`tigervnc`** (port `5901`): Headless Xvfb + TigerVNC server with VNCAuth password (`TEST_ONLY_vnc`) for RFB handshake & framebuffer update tests.

All containers MUST define Docker `healthcheck:` blocks so `docker compose up -d --wait` returns only when every service is ready.

## 2. Hardened GitHub Actions Pipeline (`.github/workflows/ci-release.yml`)
- Header: `# GOVERNANCE_EPOCH: N` (strictly incremented `N -> N+1` whenever protected governance/build/policy/lockfile/script/agent paths change; narrow exception for `dependabot[bot]` 40-char SHA-only bumps).
- Action Pinning: Every `uses:` MUST be pinned to a verified 40-character commit SHA (maintained by `.github/dependabot.yml` for `github-actions`).
- Triggers: `push` to `main`, `pull_request` targeting `main`, and tags matching `v*`.
- Dependent job rule: Every dependent job uses `if: !cancelled()` and fails with `exit 1` in its first step if any upstream `needs.<job>.result != 'success'`.

Required Check Jobs (5):
1. **`Pipeline & Governance Guard` (`ubuntu-latest`):**
   - PowerShell (`ErrorActionPreference = 'Stop'`, `PSNativeCommandUseErrorActionPreference = $true`).
   - Rejects empty `main...HEAD` diff.
   - Enforces `# GOVERNANCE_EPOCH` increment on protected paths, bans analyzer/build bypass elements in `*.csproj`, bans `#pragma warning disable` and Security/`CA5*` `SuppressMessage` in `*.cs` diffs, enforces `TASK_QUEUE.json` invariants, bans `Skip` on test attributes, and enforces monotonic test attribute counts.
2. **`Quality, Build & Unit Tests (Windows)` (`windows-latest`):**
   - `.NET 10.0.x`, `./scripts/anti-stub-check.ps1`, `dotnet restore OmniXterm.sln --locked-mode`, `dotnet format OmniXterm.sln --verify-no-changes --no-restore`, `dotnet build --configuration Release --no-restore /p:TreatWarningsAsErrors=true`.
   - Runs `OmniXterm.UnitTests` and `OmniXterm.UiTests`, parses `.trx`, and asserts `notExecuted == 0`, `failed == 0`, `passed == executed`, and `executed >= baseline`.
3. **`Docker Protocol Integration Tests (Linux)` (`ubuntu-latest`):**
   - `.NET 10.0.x`, `dotnet restore tests/OmniXterm.IntegrationTests --locked-mode`.
   - Starts `docker compose -f tests/docker/docker-compose.test.yml up -d --build --wait`, runs `OmniXterm.IntegrationTests` (`Category=Docker`), parses `.trx` against baseline, and always tears down via `docker compose down -v`.
4. **`Package & Portable E2E Smoke (Windows)` (`windows-latest`):**
   - Restores with `--locked-mode`, runs `./scripts/build-release.ps1` (which passes `-p:RestoreLockedMode=true`), unpacks `./artifacts/OmniXterm-Portable-win-x64.zip` into `./e2e-run/`, runs `OmniXterm.E2eTests`, parses `.trx` against baseline, and uploads artifacts.
5. **`CI Gate` (`ubuntu-latest`, `if: always()`):**
   - Fails unless all 4 upstream required jobs report `result == 'success'`.

## 3. Release Packaging & NFR Baseline Scripts
1. `scripts/build-release.ps1`: Publishes self-contained `win-x64` release build (`OmniXterm.UI` + `OmniXterm.Customizer`) with `PublishReadyToRun=true` and `-p:RestoreLockedMode=true`, creates `OmniXterm-Portable-win-x64.zip` (with `portable.marker`), builds `OmniXterm-Setup-win-x64.exe` (InnoSetup `MinVersion=10.0.19041`, `PrivilegesRequired=lowest`), and emits lowercase `SHA256SUMS.txt`.
2. `scripts/measure-nfr-baseline.ps1`: Launches packaged `OmniXterm.exe`, measures cold start, working set, private memory, and handle count, and guarantees process-tree termination via a real Win32 Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`).

## 4. Final E2E Smoke Suite (`tests/OmniXterm.E2eTests`)
Verifies the **actual packaged `OmniXterm.exe`** in Portable mode:
1. Measures startup time until main window is responsive (`< 1200 ms` target).
2. Verifies portable `./data/` isolation and clean process lifecycle with `0` crash dumps.
3. In M7-03: verifies FlaUI UIA3 ConPTY command execution + marker file check and clean exit with code `0`.
