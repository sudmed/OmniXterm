# CI/CD, Docker Protocol Harness, Release Packaging & Final E2E

## 1. Docker Protocol Test Harness (`tests/docker/docker-compose.test.yml`)
Provides deterministic, reproducible local & CI protocol servers with **zero external internet dependencies during test runs**:
1. **`openssh-target`** (port `2222`): OpenSSH 9.x accepting:
   - Password auth (`testuser` / `TEST_ONLY_pass123`)
   - Ephemeral test Ed25519 key (`tests/docker/keys/test_ed25519`, marked `TEST_ONLY`)
   - SFTP subsystem enabled with writable `/home/testuser/upload`
   - Keyboard-interactive / PAM enabled
   - TCP forwarding (`AllowTcpForwarding yes`) & X11 forwarding enabled
2. **`openssh-bastion`** (port `2223`): Second OpenSSH container on the same Docker network to verify 2-hop `ProxyJump` (`Client -> bastion -> target`).
3. **`nginx-internal`** (internal port `80`, NOT exposed on host): Target service reachable ONLY via SSH Local (`-L`) or Dynamic SOCKS5 (`-D`) tunnel through `openssh-target`.
4. **`vsftpd`** (port `2121` + passive `21100-21110`): FTP & explicit FTPS test server.
5. **`telnetd`** (port `2323`): Telnet server for IAC negotiation and `expect/send_secret` macro integration tests.
6. **`tigervnc`** (port `5901`): Headless Xvfb + TigerVNC server with VNCAuth password (`TEST_ONLY_vnc`) for RFB handshake & framebuffer update tests.

All containers MUST define Docker `healthcheck:` blocks so `docker compose up -d --wait` returns only when every service is ready.

## 2. GitHub Actions Pipeline (`.github/workflows/ci-release.yml`)
Triggers: `push` to `main`, `pull_request` targeting `main`, and tags matching `v*`.

Jobs:
1. **`quality-and-tests` (`windows-latest`):**
   - `powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/anti-stub-check.ps1`
   - `dotnet build OmniXterm.sln --configuration Release -v:q --nologo /p:TreatWarningsAsErrors=true`
   - `dotnet format OmniXterm.sln --verify-no-changes --no-restore`
   - `dotnet test tests/OmniXterm.UnitTests --configuration Release --no-build --verbosity minimal --blame-hang-timeout 30s --collect:"XPlat Code Coverage"`
   - `dotnet test tests/OmniXterm.UiTests --configuration Release --no-build --verbosity minimal --blame-hang-timeout 30s`
   - Coverage gate script verifying `>= 85%` line coverage on `OmniXterm.Core`, `OmniXterm.Terminal.Core`, and `OmniXterm.Protocols.Ssh`.
2. **`integration-protocols` (`ubuntu-latest`):**
   - Starts `docker compose -f tests/docker/docker-compose.test.yml up -d --wait`
   - Runs `dotnet test tests/OmniXterm.IntegrationTests --configuration Release --verbosity minimal --blame-hang-timeout 60s`
   - Always tears down harness (`docker compose down -v`).
3. **`package-and-e2e` (`windows-latest`, `needs: [quality-and-tests, integration-protocols]`):**
   - Runs `./scripts/build-release.ps1 -Version "${{ github.ref_name }}"`
   - Unpacks `./artifacts/OmniXterm-Portable-win-x64.zip` into `./e2e-run/`
   - Sets `$env:OMNIXTERM_EXE = "$PWD\e2e-run\OmniXterm.exe"`
   - Runs `dotnet test tests/OmniXterm.E2eTests --configuration Release --verbosity minimal --blame-hang-timeout 60s`
   - Generates `SHA256SUMS.txt` for all artifacts
   - Uploads artifacts via `actions/upload-artifact@v4`
   - On `v*` tag: publishes GitHub Release via `softprops/action-gh-release@v2`.

## 3. Release Packaging (`scripts/build-release.ps1`)
1. Publishes self-contained `win-x64` release build (`OmniXterm.UI` + `OmniXterm.Customizer`) with ReadyToRun (`PublishReadyToRun=true`) for fast Windows 10 cold startup.
2. Packages **Portable ZIP** (`OmniXterm-Portable-win-x64.zip`) including `portable.marker` at archive root.
3. Builds **InnoSetup Installer** (`OmniXterm-Setup-win-x64.exe`) using `scripts/installer.iss` with `MinVersion=10.0.19041`, optional Start Menu / Desktop shortcuts, and non-admin per-user install option (`PrivilegesRequired=lowest`).
4. Outputs lowercase `SHA256SUMS.txt`.

## 4. Final E2E Smoke Suite (`tests/OmniXterm.E2eTests`)
Uses `FlaUI.UIA3` against the **actual packaged `OmniXterm.exe`** in Portable mode:
1. Measures startup time until main window automation element is responsive (`< 1200 ms` target).
2. Opens a local ConPTY shell tab (`cmd.exe` or `powershell.exe`).
3. Sends command `echo OMNIXTERM_E2E_OK > e2e_marker.txt` + Enter.
4. Asserts `e2e_marker.txt` exists and contains `OMNIXTERM_E2E_OK`.
5. Closes main window cleanly, verifies process exits with code `0` within 5 seconds and leaves 0 crash dumps.
