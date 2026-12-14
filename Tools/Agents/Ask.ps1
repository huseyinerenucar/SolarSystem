<#
.SYNOPSIS
Asks Codex and/or Gemini a read-only question about this repository (second opinions, reviews, image analysis).

.DESCRIPTION
With several agents the calls run in parallel. Each answer is printed and kept in Logs/Agents
(<stamp>-<agent>.prompt.md, .answer.md, .log). Agents run from the repository root in read-only mode,
so they can read the code and docs but change nothing. Their answers are opinions to weigh.

.EXAMPLE
Tools/Agents/Ask.ps1 -Agents codex,gemini -Effort high -Prompt "Review the heat model in docs/x.md ..."
Tools/Agents/Ask.ps1 -Agents codex-cheap -Effort low -PromptFile Logs/Agents/question.md
#>
param(
    [string[]]$Agents = @('codex', 'gemini'),
    [string]$Prompt,
    [string]$PromptFile,
    [ValidateSet('low', 'medium', 'high', 'xhigh', 'max')][string]$Effort = 'medium',
    [string]$Model,
    [string]$WorkDir
)
. "$PSScriptRoot\Common.ps1"
# `powershell -File` passes an array as one string: accept "codex,gemini".
$Agents = @($Agents | ForEach-Object { $_ -split '[,\s]+' } | Where-Object { $_ })
if ($PromptFile) { $Prompt = Get-Content $PromptFile -Raw -Encoding UTF8 }
if (-not $Prompt) { throw 'Give -Prompt or -PromptFile.' }
if (-not $WorkDir) { $WorkDir = $RepoRoot }

$preamble = @"
You are giving a second opinion to the developer of a Unity 6 game in this repository (read CLAUDE.md for
the architecture; docs/yol-haritasi.md is the roadmap, docs/oyun-tasarimi.md the game design, both in Turkish).
You are read-only: do not change files. Answer in English, concise, with file:line references and the
reasons for each point. Say what you are unsure of and what you did not check.

"@
$stamp = Get-Stamp
$jobs = foreach ($a in $Agents) {
    $base = Join-Path $AgentLogs "$stamp-$a"
    Start-Job -Name $a -ScriptBlock {
        param($common, $a, $p, $m, $e, $w, $b)
        . $common
        Invoke-Agent -Agent $a -Prompt $p -Model $m -Effort $e -Mode read -WorkDir $w -LogBase $b
    } -ArgumentList "$PSScriptRoot\Common.ps1", $a, ($preamble + $Prompt), $Model, $Effort, $WorkDir, $base
}
$jobs | Wait-Job | Out-Null
foreach ($j in $jobs) {
    Write-Output "===== $($j.Name) ($(Resolve-Model $j.Name $Model), effort $Effort)"
    Receive-Job $j 2>&1 | ForEach-Object { $_ }
    Remove-Job $j
}
Write-Output "Logs: $AgentLogs\$stamp-*"
