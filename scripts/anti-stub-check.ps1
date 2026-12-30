$ErrorActionPreference = "Stop"
$patterns = @(
    "NotImplementedException",
    "//\s*TODO\b",
    "//\s*FIXME\b",
    "//\s*HACK\b",
    "catch\s*(\([^)]*\))?\s*\{\s*\}"
)

$violations = @()
Get-ChildItem -Path "src" -Recurse -Include *.cs | ForEach-Object {
    $file = $_.FullName
    $lineNum = 0
    Get-Content $file | ForEach-Object {
        $lineNum++
        foreach ($p in $patterns) {
            if ($_ -match $p) {
                $violations += "${file}:${lineNum} matches '$p' -> $($_.Trim())"
            }
        }
    }
}

if ($violations.Count -gt 0) {
    Write-Host "ANTI-STUB GATE FAILED:" -ForegroundColor Red
    $violations | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}

Write-Host "Anti-stub gate passed (0 violations)." -ForegroundColor Green
exit 0
