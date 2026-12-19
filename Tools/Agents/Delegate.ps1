<#
.SYNOPSIS
Hands one self-contained coding task to Codex or Gemini in its own git worktree, then compile-checks
and commits the result on branch agent/<Name>. Run it in the background; several can run at once.

.DESCRIPTION
1. Creates .claude/worktrees/<Name> (New-AgentWorktree.ps1) from -Base.
2. Runs the agent in write mode there with the task file and the project rules below.
3. Runs Compile-Check.ps1 on the worktree; when it fails, gives the errors back to the agent
   (up to -FixRounds times).
4. Commits whatever the agent changed on agent/<Name> (never pushes, never merges).
5. Writes Logs/Agents/<Name>.report.md: answer, compile result, diff stat.

The caller (Claude) reviews the diff, merges the branch into the main checkout, and runs the Unity
tests there. Task files live in docs/paralel-isler/ (see docs/paralel-calisma.md for the format).

.EXAMPLE
Tools/Agents/Delegate.ps1 -Name heat-core -Agent codex -Effort high -TaskFile docs/paralel-isler/isi-cekirdegi.md
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9][a-z0-9-]*$')][string]$Name,
    [Parameter(Mandatory)][string]$TaskFile,
    [ValidateSet('codex', 'codex-cheap', 'gemini', 'gemini-low')][string]$Agent = 'codex',
    [ValidateSet('low', 'medium', 'high', 'xhigh', 'max')][string]$Effort = 'high',
    [string]$Model,
    [string]$Base = 'HEAD',
    [int]$FixRounds = 2,
    [string[]]$Assemblies = @('SolarSystem', 'SolarSystem.Editor', 'SolarSystem.Tests.EditMode', 'SolarSystem.Tests.PlayMode')
)
. "$PSScriptRoot\Common.ps1"
$task = Get-Content (Resolve-Path $TaskFile) -Raw -Encoding UTF8
$wt = (& "$PSScriptRoot\New-AgentWorktree.ps1" -Name $Name -Base $Base | Select-Object -Last 1)
$stamp = Get-Stamp
$report = Join-Path $AgentLogs "$Name.report.md"

$rules = @"
You are working in a git worktree of a Unity 6 project (C#), at $wt. Change files only inside it.
Read CLAUDE.md first: it describes the architecture and the rules. The task is below.

Rules:
- Unity cannot open this worktree. Do not create or edit .meta files, scenes (.unity), prefabs or other
  YAML assets: Unity generates .meta files when the work is merged. If the task needs a scene or asset
  change, describe it in your final answer instead.
- Keep to the files and folders the task names. Other agents work in parallel on other files.
- New code goes in the assembly of its folder (Assets/Scripts = SolarSystem, Assets/Scripts/Editor =
  SolarSystem.Editor, Assets/Tests/EditMode and Assets/Tests/PlayMode = tests). Prefer pure C# that
  EditMode tests can reach; add EditMode tests (NUnit) for the logic you write.
- Never use FixedUpdate (a test fails on it); per-step code subscribes to SimulationLoop events.
  Gameplay randomness comes from SimulationLoop.Random. Saved state goes through ISaveable.
- Compile check (it may be blocked by your sandbox; then skip it, the script runs it after you and
  gives you the errors): powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\Compile-Check.ps1" -Root "$wt"
  It must print OK for every assembly before you finish. You cannot run Unity tests here.
- Do not commit; the script commits after you. Do not touch git config or other worktrees.
- Code comments and identifiers in English; follow the style of nearby code.
- End with a short report: what you changed (files), how it is tested, what you could not do or verify,
  and any scene/asset steps someone with the Unity editor must take.

Task:

$task
"@

$log = @("# $Name ($Agent, effort $Effort)", "", "Worktree: $wt", "Branch: agent/$Name", "")
$answer = Invoke-Agent -Agent $Agent -Prompt $rules -Model $Model -Effort $Effort -Mode write -WorkDir $wt -LogBase (Join-Path $AgentLogs "$stamp-$Name")
$log += '## Agent answer', '', $answer, ''

for ($round = 0; ; $round++) {
    $check = & powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\Compile-Check.ps1" -Root $wt -MainCheckout $MainCheckout -Assemblies ($Assemblies -join ',') 2>&1 | Out-String
    $ok = $LASTEXITCODE -eq 0
    $log += "## Compile check (round $round)", '', '```', $check.Trim(), '```', ''
    if ($ok -or $round -ge $FixRounds) { break }
    $fix = "The compile check in $wt fails:`n`n$check`n`nFix these errors (same rules as before: only the task's files, no .meta or scene edits, no commit), then run the check again."
    $answer = Invoke-Agent -Agent $Agent -Prompt $fix -Model $Model -Effort $Effort -Mode write -WorkDir $wt -LogBase (Join-Path $AgentLogs "$stamp-$Name-fix$round")
    $log += "## Agent answer (fix $($round + 1))", '', $answer, ''
}

$ErrorActionPreference = 'Continue'
# Undo edits the task never allows (tools sometimes append to CLAUDE.md/AGENTS.md on their own).
$protected = @('CLAUDE.md', 'AGENTS.md', 'GEMINI.md', '.gitignore', '.gitattributes', 'ProjectSettings', 'Packages', '.claude', '.codex')
foreach ($p in $protected) {
    if (Test-Path (Join-Path $wt $p)) { & git -C $wt checkout HEAD -- $p 2>&1 | Out-Null }
}
& git -C $wt add -A -- . ':!*.meta' ':!*.unity' ':!*.prefab' ':!*.asset' ':!Temp' 2>&1 | Out-Null
$outside = & git -C $wt diff --cached --name-only | Where-Object { $_ -notmatch '^(Assets/Scripts|Assets/Tests|docs|Tools)/' }
if ($outside) { $log += '## Warning: files outside Assets/Scripts, Assets/Tests, docs, Tools', '', ($outside | ForEach-Object { "- $_" }), '' }
# Commit as the repository's usual author (no global git identity on this machine).
$author = (& git -C $MainCheckout log -1 --format='%an|%ae') -split '\|'
$staged = & git -C $wt diff --cached --stat
if ($staged) {
    $status = if ($ok) { 'compiles' } else { 'DOES NOT COMPILE' }
    & git -C $wt -c "user.name=$($author[0])" -c "user.email=$($author[1])" commit -q -m "Agent task $Name ($Agent, $status)" -m "Task file: $TaskFile" 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { $log += '## Commit', '', 'COMMIT FAILED; changes are staged in the worktree.' }
    else { $log += '## Commit', '', '```', ((& git -C $wt log -1 --stat --format='%h %s') -join "`n"), '```' }
} else {
    $log += '## Commit', '', 'No changes.'
}
$log += '', "Result: $(if ($ok) { 'OK' } else { 'COMPILE FAILED' })"
Set-Content -Path $report -Value ($log -join "`n") -Encoding utf8
Write-Output "Report: $report"
if (-not $ok) { exit 1 }
