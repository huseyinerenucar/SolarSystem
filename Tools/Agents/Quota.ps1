<#
.SYNOPSIS
Shows how much Gemini (Antigravity) and Codex quota is left, to pick who takes a task.
#>
. "$PSScriptRoot\Common.ps1"

Write-Output '== Gemini (agy usage)'
try { & $AgyExe usage 2>&1 | ForEach-Object { "  $_" } } catch { "  agy unavailable: $_" }

Write-Output '== Codex (last rate_limits in ~/.codex/sessions)'
$latest = Get-ChildItem (Join-Path $env:USERPROFILE '.codex\sessions') -Recurse -Filter 'rollout-*.jsonl' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 5
$found = $false
foreach ($f in $latest) {
    $line = Select-String -Path $f.FullName -Pattern '"rate_limits"' | Select-Object -Last 1
    if (-not $line) { continue }
    $json = $line.Line | ConvertFrom-Json
    $rl = $json.payload.rate_limits
    if (-not $rl) { $rl = $json.rate_limits }
    if (-not $rl) { continue }
    foreach ($w in 'primary', 'secondary') {
        $x = $rl.$w
        $reset = [DateTimeOffset]::FromUnixTimeSeconds([int64]$x.resets_at).LocalDateTime
        $label = if ($w -eq 'primary') { '5-hour ' } else { 'weekly ' }
        Write-Output ("  {0} used {1,5:N1}%  resets {2:yyyy-MM-dd HH:mm}" -f $label, $x.used_percent, $reset)
    }
    Write-Output "  (as of $($f.LastWriteTime.ToString('yyyy-MM-dd HH:mm')), plan $($rl.plan_type))"
    $found = $true
    break
}
if (-not $found) { Write-Output '  no rate_limits entry found; run one codex exec first' }
