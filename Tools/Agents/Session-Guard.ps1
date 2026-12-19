<#
.SYNOPSIS
Keeps the Claude sessions that share this checkout out of each other's way. Runs as a hook
(.claude/settings.json); also by hand: -Status shows who holds what; -Release, run from a session's
own shell tool, gives up that session's editor lock and file claims (by hand: -Release -Session <id>);
-Classify '<command>' says whether a shell command would take the editor lock.

.DESCRIPTION
One Unity editor and one working tree serve every session.

Editor lock (hook events Pre and Post on Bash/PowerShell). A command that changes the editor's
state (test run, Play Mode, recompile, script eval, capture, Run-Tests.ps1, batch mode) takes
Logs/Agents/editor-lock.json for its session. Another session's such command is refused while
the lock is held: while the holder's command runs, for IdleSeconds after its last one, and, if
the editor is still in Play Mode, for up to PlaySeconds after it. Reading (editor status,
console get, test status) is never refused. A script eval that edits scenes or assets while the
editor plays is refused for everybody: Unity throws those edits away when Play Mode ends.

File claims (hook event Edit on Edit/Write). The first edit of a file in the main checkout
claims it in Logs/Agents/claims.json. An edit by another session, while the file still has
uncommitted changes and the claim is younger than ClaimHours, is refused once with the
claimant's id; the same edit again goes through and takes the claim. Worktrees are not checked.

The hook reads the tool call as JSON on stdin and refuses with exit code 2 and a message on
stderr. Any failure of its own lets the call through.
#>
param(
    [ValidateSet('Pre', 'Post', 'Edit')][string]$Event,
    [switch]$Status,
    [switch]$Release,
    [string]$Session,
    [string]$Classify,
    [int]$IdleSeconds = 120,
    [int]$PlaySeconds = 900,
    [int]$BusySeconds = 2400,
    [double]$ClaimHours = 3
)

$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$dir = Join-Path $root 'Logs\Agents'
$lockPath = Join-Path $dir 'editor-lock.json'
$claimsPath = Join-Path $dir 'claims.json'
$now = (Get-Date).ToUniversalTime()

function Read-Json([string]$path) {
    try { if (Test-Path $path) { return Get-Content $path -Raw -Encoding UTF8 | ConvertFrom-Json } } catch { }
    return $null
}

function Write-Json([string]$path, $value) {
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force $dir | Out-Null }
    $temp = "$path.$PID.tmp"
    $value | ConvertTo-Json -Depth 5 | Out-File $temp -Encoding utf8
    Move-Item $temp $path -Force
}

function Stamp([datetime]$t) { $t.ToString('yyyy-MM-ddTHH:mm:ssZ') }
function Age($stamp) { ($now - [datetime]::Parse($stamp).ToUniversalTime()).TotalSeconds }
function Short([string]$id) { if ($id.Length -gt 8) { $id.Substring(0, 8) } else { $id } }

function Test-Playing {
    try {
        $out = & unity command editor status --project-path $root 2>$null | Out-String
        return $out -match 'status:\s*playing'
    } catch { return $false }
}

# A test run started with --async-tests outlives the command that started it.
function Test-Running {
    try {
        $out = & unity command test status --project-path $root 2>$null | Out-String
        return $out -match 'status:\s*running'
    } catch { return $false }
}

# The commands in a shell call that change the editor's state. Only where a command can start
# (line start, after ; & | ( or do/then/else), so that the words inside a commit message or an
# echo do not count. Test-SessionGuard.ps1 holds the cases.
function Get-EditorChanges([string]$command) {
    $at = '(?<=^|[;&|(\r\n]\s*|\b(?:do|then|else)\s+)(?:&\s*)?["'']?[^\s"'';|&]*'
    return [regex]::Matches($command, $at + 'unity(\.exe)?["'']?\s+command\s+(test\s+run|editor\.playmode\s+\w+|script\s+(recompile(?!_status)|eval)|capture\s+\w+)|' +
        $at + 'Run-Tests\.ps1(?![^\r\n|;&]*-List)|-File\s+["'']?[^\s"'']*Run-Tests\.ps1(?![^\r\n|;&]*-List)|Unity\.exe["'']?\s[^\r\n]*-batchmode', 'IgnoreCase')
}

if ($PSBoundParameters.ContainsKey('Classify')) {
    $found = Get-EditorChanges $Classify
    if ($found.Count -gt 0) { 'changes' } else { 'reads' }
    return
}

function Refuse([string]$message) {
    if ($script:mutex) { try { $script:mutex.ReleaseMutex() } catch { } }
    [Console]::Error.WriteLine($message)
    exit 2
}

if ($Status) {
    $lock = Read-Json $lockPath
    if ($lock) { "Editor: session $($lock.session), last command $([int](Age $lock.last)) s ago, running: $($lock.busy), $($lock.purpose)" } else { 'Editor: free' }
    $claims = Read-Json $claimsPath
    if ($claims) { $claims.PSObject.Properties | Sort-Object { $_.Value.time } | ForEach-Object { "{0}  {1}  {2}" -f (Short $_.Value.session), $_.Value.time, $_.Name } }
    return
}

function Clear-Session([string]$id) {
    $lock = Read-Json $lockPath
    if ($lock -and $lock.session -eq $id) { Remove-Item $lockPath -Force }
    $claims = Read-Json $claimsPath
    if ($claims) {
        $kept = [ordered]@{}
        foreach ($p in $claims.PSObject.Properties) { if ($p.Value.session -ne $id) { $kept[$p.Name] = $p.Value } }
        Write-Json $claimsPath $kept
    }
}

if ($Release) {
    # Run by a session's own shell tool, the hook has already released that session (it knows the
    # caller's id; this script does not). By hand, name the session.
    if (-not $Session) { 'Released this session''s editor lock and file claims (done by the hook; by hand pass -Session <id>).'; return }
    Clear-Session $Session
    "Released the editor lock and file claims of session $Session"
    return
}

$mutex = $null
try {
    $call = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $me = "$($call.session_id)"
    if (-not $me) { exit 0 }
    # One hook at a time decides and writes: two sessions must not both find the editor free.
    $mutex = New-Object System.Threading.Mutex($false, 'Global\SolarSystemSessionGuard')
    try { [void]$mutex.WaitOne(10000) } catch [System.Threading.AbandonedMutexException] { }

    if ($Event -eq 'Edit') {
        $file = "$($call.tool_input.file_path)"
        if (-not $file) { exit 0 }
        $full = [System.IO.Path]::GetFullPath($file)
        if (-not $full.StartsWith($root + '\', [System.StringComparison]::OrdinalIgnoreCase)) { exit 0 }
        $relative = $full.Substring($root.Length + 1).Replace('\', '/')
        if ($relative -match '^(\.claude/worktrees|Logs|Library|Temp|obj|UserSettings)/') { exit 0 }

        $claims = Read-Json $claimsPath
        $table = [ordered]@{}
        if ($claims) { foreach ($p in $claims.PSObject.Properties) { if ((Age $p.Value.time) -lt $ClaimHours * 3600) { $table[$p.Name] = $p.Value } } }
        $claim = $table[$relative]
        $refuse = $null
        if ($claim -and $claim.session -ne $me -and "$($claim.warned)" -ne $me) {
            $dirty = & git -C $root status --porcelain -- $relative 2>$null | Out-String
            if ($dirty.Trim()) {
                $claim | Add-Member -NotePropertyName warned -NotePropertyValue $me -Force
                $refuse = "Another session ($(Short $claim.session)) edited $relative $([int]((Age $claim.time) / 60)) min ago and its change is not committed. " +
                    "Agree with it first (ListAgents, SendMessage) or make your change in a worktree (Tools/Agents/New-AgentWorktree.ps1). " +
                    "If the edit must go here, repeat it: it goes through and the file becomes yours." +
                    $(if ($relative -match '\.md$') { " A document shared by several sessions is committed right after it is edited (git add that path only), so ask that session to commit its change first; then this edit is not refused and each session's text lands in its own commit." } else { '' })
            }
        }
        if (-not $refuse) { $table[$relative] = [pscustomobject]@{ session = $me; time = (Stamp $now) } }
        Write-Json $claimsPath $table
        if ($refuse) { Refuse $refuse }
        exit 0
    }

    $command = "$($call.tool_input.command)"
    $lock = Read-Json $lockPath
    $changes = Get-EditorChanges $command

    if ($Event -eq 'Pre' -and $command -match 'Session-Guard\.ps1["'']?\s+-Release(?!\s+-Session)') {
        Clear-Session $me
        exit 0
    }

    if ($Event -eq 'Post') {
        # Only the command that took the lock ends it: a status read by the same session does not.
        if ($changes.Count -gt 0 -and $lock -and $lock.session -eq $me -and $lock.busy) {
            $lock.busy = $false
            $lock.last = Stamp $now
            Write-Json $lockPath $lock
        }
        exit 0
    }

    # Pre: only commands that change the editor's state need the lock.
    if ($changes.Count -eq 0) { exit 0 }
    $purpose = ($changes[0].Value -replace '\s+', ' ').Trim()

    if ($lock -and $lock.session -ne $me) {
        $idle = Age $lock.last
        $held = $false
        if ($lock.busy) { $held = $idle -lt $BusySeconds }
        elseif ($idle -lt $IdleSeconds) { $held = $true }
        elseif (Test-Running) { $held = $idle -lt $BusySeconds }
        elseif ($idle -lt $PlaySeconds) { $held = Test-Playing }
        if ($held) {
            Refuse ("The Unity editor is in use by another session ($(Short $lock.session): $($lock.purpose), last command $([int]$idle) s ago). " +
                "It is free $IdleSeconds s after that session's last editor command (up to $([int]($PlaySeconds / 60)) min while it leaves the editor in Play Mode). " +
                "Wait and retry, or ask it (ListAgents, SendMessage). Reading works meanwhile (editor status, console get, test status), " +
                "and Tools/Agents/Compile-Check.ps1 compiles without the editor. Do not stop its Play Mode or test run.")
        }
    }

    $code = $command
    if ($command -match 'script\s+eval[^\r\n]*--file\s+["'']?([^"''\s]+)') {
        try { if (Test-Path $Matches[1]) { $code += "`n" + (Get-Content $Matches[1] -Raw) } } catch { }
    }
    if ($command -match 'script\s+eval' -and $code -match 'EditorSceneManager\.(Save|Mark|Open|New)|AssetDatabase\.(Create|Delete|Move|Save|Import)|SetDirty|ExecuteMenuItem|PrefabUtility\.(Save|Apply)' -and (Test-Playing)) {
        Refuse 'The editor is in Play Mode: Unity discards scene changes made now when Play Mode ends, and asset work belongs outside it. Stop Play Mode (if this session started it) and run this again.'
    }

    Write-Json $lockPath ([pscustomobject]@{ session = $me; since = $(if ($lock -and $lock.session -eq $me) { $lock.since } else { Stamp $now }); last = (Stamp $now); busy = $true; purpose = $purpose })
    exit 0
}
catch {
    # A broken guard must not stop work.
    exit 0
}
finally {
    if ($mutex) { try { $mutex.ReleaseMutex() } catch { } }
}
