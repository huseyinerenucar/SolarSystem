# Shared paths and helpers for the agent scripts. Dot-source it: . "$PSScriptRoot\Common.ps1"
$ErrorActionPreference = 'Stop'

$script:AgyExe = Join-Path $env:LOCALAPPDATA 'agy\bin\agy.exe'
$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
# The main checkout (not a worktree): it owns Library, the generated csproj files and the Unity editor.
$script:MainCheckout = Split-Path ((& git -C $RepoRoot rev-parse --path-format=absolute --git-common-dir).Trim()) -Parent
$script:AgentLogs = Join-Path $MainCheckout 'Logs\Agents'
New-Item -ItemType Directory -Force $AgentLogs | Out-Null

function Get-CodexExe {
    # The copy bundled with the Codex desktop app updates with the app; the standalone copy is stale.
    $pkg = Get-AppxPackage OpenAI.Codex -ErrorAction SilentlyContinue
    if (-not $pkg) { throw 'Codex desktop app not installed (Get-AppxPackage OpenAI.Codex).' }
    Join-Path $pkg.InstallLocation 'app\resources\codex.exe'
}

# Default models per tier. Check `agy models` and `codex debug models` when new ones appear.
$script:Models = @{
    'codex'       = 'gpt-6.3-astra'   # strongest coding/agentic; verify facts it states
    'codex-cheap' = 'gpt-6.2-sol'     # cheaper, fewer hallucinations; simple tasks, fact questions
    'gemini'      = 'gemini-4-hydrogen-high'
    'gemini-low'  = 'gemini-4-hydrogen-low'
}

function Resolve-Model([string]$Agent, [string]$Model) {
    if ($Model) { return $Model }
    if ($Models.ContainsKey($Agent)) { return $Models[$Agent] }
    throw "Unknown agent '$Agent' (codex, codex-cheap, gemini, gemini-low)"
}

function Get-Stamp { Get-Date -Format 'yyyyMMdd-HHmmss' }

# Runs one prompt through Codex or Gemini and returns the final answer text.
# Mode 'read' cannot change files; 'write' may edit files under $WorkDir only.
function Invoke-Agent {
    param(
        [Parameter(Mandatory)][ValidateSet('codex', 'codex-cheap', 'gemini', 'gemini-low')][string]$Agent,
        [Parameter(Mandatory)][string]$Prompt,
        [string]$Model,
        [ValidateSet('low', 'medium', 'high', 'xhigh', 'max')][string]$Effort = 'medium',
        [ValidateSet('read', 'write')][string]$Mode = 'read',
        [string]$WorkDir = $RepoRoot,
        [Parameter(Mandatory)][string]$LogBase,
        [int]$TimeoutSeconds = 1800
    )
    $Model = Resolve-Model $Agent $Model
    # Windows PowerShell 5.1 pipes text to native programs as ASCII by default; prompts are Turkish too.
    $OutputEncoding = [Console]::InputEncoding = [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
    # In Windows PowerShell 5.1 a native program's stderr line under 'Stop' aborts the call.
    $ErrorActionPreference = 'Continue'
    $promptFile = "$LogBase.prompt.md"
    $answerFile = "$LogBase.answer.md"
    Set-Content -Path $promptFile -Value $Prompt -Encoding utf8
    if ($Agent -like 'codex*') {
        $cx = Get-CodexExe
        $sandbox = if ($Mode -eq 'write') { 'workspace-write' } else { 'read-only' }
        # Prompt on stdin; codex exec waits for stdin to close, so a file is piped in (never the console).
        $cxArgs = @('exec', '-m', $Model, '-c', "model_reasoning_effort=$Effort", '-s', $sandbox,
                  '--skip-git-repo-check', '-C', $WorkDir, '-o', $answerFile, '--color', 'never', '-')
        Get-Content $promptFile -Raw | & $cx @cxArgs *> "$LogBase.log"
    } else {
        $agyMode = if ($Mode -eq 'write') { 'auto' } else { 'plan' }
        Push-Location $WorkDir
        try {
            # Long prompts with quotes do not survive the Windows command line: pass a pointer to the file.
            $pointer = "Your full instructions are in the file $promptFile. Read it first and follow it exactly."
            & $AgyExe -p $pointer --add-dir $AgentLogs --model $Model --effort $Effort --mode $agyMode --dangerously-skip-permissions `
                --print-timeout "$($TimeoutSeconds)s" --disable-slash-commands 2> "$LogBase.log" |
                Set-Content -Path $answerFile -Encoding utf8
        } finally { Pop-Location }
    }
    if (-not (Test-Path $answerFile) -or -not (Get-Content $answerFile -Raw -Encoding UTF8)) {
        $err = Get-Content "$LogBase.log" -Encoding UTF8 -ErrorAction SilentlyContinue | Where-Object { $_ -match '^(error|AGY_ERROR|ERROR)[: ]' } | Select-Object -First 1
        Set-Content $answerFile "(no answer: $err; see $LogBase.log)" -Encoding utf8
    }
    Get-Content $answerFile -Raw -Encoding UTF8
}
