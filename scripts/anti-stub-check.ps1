Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$srcDir = Join-Path (Get-Location) "src"
if (-not (Test-Path -LiteralPath $srcDir)) {
    Write-Host "Anti-stub gate passed (src/ not populated yet)." -ForegroundColor Green
    exit 0
}

$linePatterns = @(
    @{ Name = "NotImplementedException"; Regex = "\bNotImplementedException\b" },
    @{ Name = "TODO comment";            Regex = "(?://+|/\*+)\s*TODO\b" },
    @{ Name = "FIXME comment";           Regex = "(?://+|/\*+)\s*FIXME\b" },
    @{ Name = "HACK comment";            Regex = "(?://+|/\*+)\s*HACK\b" }
)

$emptyCatchRegex = [regex]'(?s)\bcatch\b(?:\s*\([^)]*\))?(?:\s*when\s*\([^)]*\))?\s*\{\s*(?:(?://[^\n]*|/\*.*?\*/)\s*)*\}'
$violations = New-Object System.Collections.Generic.List[string]

$csFiles = @(Get-ChildItem -Path $srcDir -Recurse -Filter "*.cs" -File |
    Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' })

foreach ($file in $csFiles) {
    $lines = [System.IO.File]::ReadAllLines($file.FullName)
    for ($i = 0; $i -lt $lines.Length; $i++) {
        $lineText = $lines[$i]
        foreach ($p in $linePatterns) {
            if ($lineText -match $p.Regex) {
                $violations.Add("$($file.FullName):$($i + 1) [$($p.Name)] -> $($lineText.Trim())")
            }
        }
    }

    $rawText = [System.IO.File]::ReadAllText($file.FullName)
    foreach ($m in $emptyCatchRegex.Matches($rawText)) {
        $lineNum = ($rawText.Substring(0, $m.Index) -split "`n").Count
        $violations.Add("$($file.FullName):$lineNum [Empty catch block]")
    }
}

if ($violations.Count -gt 0) {
    Write-Host "ANTI-STUB GATE FAILED ($($violations.Count) violation(s)):" -ForegroundColor Red
    foreach ($v in $violations) {
        Write-Host "  $v" -ForegroundColor Red
    }
    exit 1
}

Write-Host "Anti-stub gate passed ($($csFiles.Count) C# files scanned, 0 violations)." -ForegroundColor Green
exit 0
