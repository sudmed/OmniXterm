param(
    [string]$Version = "0.1.0",
    [string]$OutputDir = "artifacts",
    [switch]$SkipInstaller
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Get-Location).Path
$normalizedVersion = "0.1.0"
if ($Version -match '^v?(\d+\.\d+\.\d+(?:\.\d+)?)$') {
    $normalizedVersion = $Matches[1]
}

$artifactsRoot = Join-Path $repoRoot $OutputDir
$publishDir = Join-Path $artifactsRoot "publish-win-x64"
$portableStagingDir = Join-Path $artifactsRoot "portable-staging"

if (Test-Path -LiteralPath $artifactsRoot) {
    Remove-Item -LiteralPath $artifactsRoot -Recurse -Force
}

New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
New-Item -ItemType Directory -Path $portableStagingDir -Force | Out-Null

Write-Host "Publishing OmniXterm.UI (win-x64, self-contained, ReadyToRun, Version=$normalizedVersion)..." -ForegroundColor Cyan
dotnet publish (Join-Path $repoRoot "src/OmniXterm.UI/OmniXterm.UI.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishReadyToRun=true `
    -p:RestoreLockedMode=true `
    -p:Version=$normalizedVersion `
    -p:TreatWarningsAsErrors=true `
    --output $publishDir `
    --nologo `
    -v:q

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed for OmniXterm.UI with exit code $LASTEXITCODE."
}

$customizerProj = Join-Path $repoRoot "src/OmniXterm.Customizer/OmniXterm.Customizer.csproj"
if (Test-Path -LiteralPath $customizerProj) {
    Write-Host "Publishing OmniXterm.Customizer (win-x64)..." -ForegroundColor Cyan
    dotnet publish $customizerProj `
        --configuration Release `
        --runtime win-x64 `
        --self-contained true `
        -p:PublishReadyToRun=true `
        -p:RestoreLockedMode=true `
        -p:Version=$normalizedVersion `
        -p:TreatWarningsAsErrors=true `
        --output $publishDir `
        --nologo `
        -v:q

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for OmniXterm.Customizer with exit code $LASTEXITCODE."
    }
}

$exePath = Join-Path $publishDir "OmniXterm.exe"
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Expected published executable not found at '$exePath'."
}

Copy-Item -Path (Join-Path $publishDir "*") -Destination $portableStagingDir -Recurse -Force
Set-Content -Path (Join-Path $portableStagingDir "portable.marker") -Value "portable" -NoNewline -Encoding Ascii

$portableZip = Join-Path $artifactsRoot "OmniXterm-Portable-win-x64.zip"
Write-Host "Creating Portable ZIP: $portableZip" -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $portableStagingDir "*") -DestinationPath $portableZip -CompressionLevel Optimal -Force

if (-not $SkipInstaller) {
    $isccCmd = Get-Command iscc -ErrorAction SilentlyContinue
    $isccPath = if ($null -ne $isccCmd) {
        $isccCmd.Source
    }
    elseif (Test-Path -LiteralPath "C:\Program Files (x86)\Inno Setup 6\ISCC.exe") {
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
    }
    else {
        $null
    }

    if ($null -ne $isccPath) {
        Write-Host "Building InnoSetup Installer via $isccPath..." -ForegroundColor Cyan
        $issScript = Join-Path $repoRoot "scripts/installer.iss"
        & $isccPath "/DMyAppVersion=$normalizedVersion" "/DPublishDir=$publishDir" "/DOutputDir=$artifactsRoot" $issScript
        if ($LASTEXITCODE -ne 0) {
            throw "ISCC failed with exit code $LASTEXITCODE."
        }
    }
    else {
        Write-Host "Inno Setup (ISCC.exe) not found; skipping installer build." -ForegroundColor Yellow
    }
}

Remove-Item -LiteralPath $publishDir -Recurse -Force
Remove-Item -LiteralPath $portableStagingDir -Recurse -Force

$shaLines = New-Object System.Collections.Generic.List[string]
$releaseFiles = @(Get-ChildItem -Path $artifactsRoot -File |
    Where-Object { $_.Extension -in @(".zip", ".exe") } |
    Sort-Object -Property Name)

foreach ($file in $releaseFiles) {
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $shaLines.Add("$hash  $($file.Name)")
}

$shaPath = Join-Path $artifactsRoot "SHA256SUMS.txt"
[System.IO.File]::WriteAllLines($shaPath, $shaLines, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Release artifacts generated in '$artifactsRoot':" -ForegroundColor Green
Get-ChildItem -Path $artifactsRoot -File | ForEach-Object { Write-Host "  $($_.Name) ($($_.Length) bytes)" }
