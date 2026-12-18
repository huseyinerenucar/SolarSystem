<#
.SYNOPSIS
Runs the test fixtures that a change needs, through the Unity CLI and the open editor, and keeps
the date each fixture last ran in Tests/history.json.

.DESCRIPTION
Fixtures are grouped by area in categories.json (editor and playmode fixtures, and the path
prefixes whose changes they cover). Pick what to run:

  -Changed            fixtures of every category that covers a file changed since -Base
                      (default HEAD: the uncommitted work)
  -Category a,b       fixtures of the named categories
  -Fixture X,Y        fixtures by name (a test name filter works too: "DrivingTests.Cargo")
  -Stale 14           with any of the above: also fixtures not run for that many days
                      (alone: only those)
  -All                everything; for a merge to main, not for everyday work
  -List               print the plan and the history, run nothing
  -SkipPlayMode       editor fixtures only

A fixture is recorded only when its run finished. The editor must have no unsaved scene: the
script does not save for you.
#>
param(
    [string[]]$Category,
    [string[]]$Fixture,
    [switch]$Changed,
    [string]$Base = 'HEAD',
    [int]$Stale = 0,
    [switch]$All,
    [switch]$List,
    [switch]$SkipPlayMode,
    [int]$TimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$categories = Get-Content "$PSScriptRoot\categories.json" -Raw | ConvertFrom-Json
$historyPath = Join-Path $root 'Tests\history.json'
$history = @{}
if (Test-Path $historyPath) {
    (Get-Content $historyPath -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $history[$_.Name] = $_.Value }
}

# Every fixture with its mode, from the map.
$modeOf = [ordered]@{}
foreach ($c in $categories.PSObject.Properties) {
    foreach ($f in $c.Value.editor) { $modeOf[$f] = 'editor' }
    foreach ($f in $c.Value.playmode) { $modeOf[$f] = 'playmode' }
}

$plan = [ordered]@{}
function Add-Fixture([string]$name, [string]$why) {
    if (-not $plan.Contains($name)) { $plan[$name] = $why }
}
function Add-Category([string]$name, [string]$why) {
    $c = $categories.$name
    if ($null -eq $c) { throw "Unknown category '$name'. Known: $($categories.PSObject.Properties.Name -join ', ')" }
    foreach ($f in @($c.editor) + @($c.playmode)) { Add-Fixture $f $why }
}

if ($All) { foreach ($f in $modeOf.Keys) { Add-Fixture $f 'all' } }
foreach ($c in $Category) { foreach ($n in $c -split ',') { Add-Category $n.Trim() "category $($n.Trim())" } }
foreach ($f in $Fixture) { foreach ($n in $f -split ',') { Add-Fixture $n.Trim() 'named' } }
if ($Changed) {
    Push-Location $root
    try {
        $files = @(git -c core.quotepath=false diff --name-only $Base 2>$null) + @(git -c core.quotepath=false ls-files --others --exclude-standard 2>$null)
    } finally { Pop-Location }
    $files = $files | Where-Object { $_ } | Sort-Object -Unique
    foreach ($c in $categories.PSObject.Properties) {
        $hit = $files | Where-Object { $file = $_; $c.Value.paths | Where-Object { $file.StartsWith($_) } } | Select-Object -First 1
        if ($hit) { Add-Category $c.Name "changed: $hit" }
    }
    # A changed test file runs its own fixture.
    foreach ($file in $files) {
        if ($file -match '^Assets/Tests/(EditMode|PlayMode)/.+\.cs$') {
            $text = Get-Content (Join-Path $root $file) -Raw -ErrorAction SilentlyContinue
            if ($text -match 'class\s+(\w+)') {
                $name = $Matches[1]
                if (-not $modeOf.Contains($name)) {
                    if ($file -like '*/EditMode/*') { $modeOf[$name] = 'editor' } else { $modeOf[$name] = 'playmode' }
                    Write-Warning "$name is in no category: add it to Tools/Tests/categories.json"
                }
                Add-Fixture $name "changed: $file"
            }
        }
    }
}
if ($Stale -gt 0) {
    $limit = (Get-Date).ToUniversalTime().AddDays(-$Stale)
    foreach ($f in $modeOf.Keys) {
        $last = $null
        if ($history.ContainsKey($f)) { $last = [datetime]::Parse($history[$f].lastRun).ToUniversalTime() }
        if ($null -eq $last) { Add-Fixture $f 'never run' }
        elseif ($last -lt $limit) { Add-Fixture $f "not run for $([int]((Get-Date).ToUniversalTime() - $last).TotalDays) days" }
    }
}

function Get-Mode([string]$name) {
    $fixture = ($name -split '\.')[0]
    if ($modeOf.Contains($fixture)) { return $modeOf[$fixture] }
    throw "Fixture '$fixture' is in no category: add it to Tools/Tests/categories.json"
}

if ($List -or $plan.Count -eq 0) {
    if ($plan.Count -eq 0 -and -not $List) { Write-Host 'Nothing selected. Use -Changed, -Category, -Fixture, -Stale or -All.' }
    foreach ($f in $plan.Keys) { Write-Host ("RUN   {0,-28} {1,-8} {2}" -f $f, (Get-Mode $f), $plan[$f]) }
    Write-Host ''
    foreach ($f in $modeOf.Keys) {
        if ($history.ContainsKey($f)) {
            $h = $history[$f]
            Write-Host ("{0,-28} {1,-8} last {2}  {3,-6} passed {4} in a row" -f $f, $modeOf[$f], $h.lastRun.Substring(0, 10), $h.lastResult, $h.passStreak)
        } else {
            Write-Host ("{0,-28} {1,-8} never run" -f $f, $modeOf[$f])
        }
    }
    return
}

function Invoke-Unity([string[]]$arguments) {
    # Windows PowerShell turns a native command's stderr into an error record: read stdout only.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $out = & unity command @arguments --project-path $root --format json 2>$null | Out-String }
    finally { $ErrorActionPreference = $previous }
    return $out
}

# While a run is polled, keep this session's editor lock fresh (Tools/Agents/Session-Guard.ps1):
# the hook that took it saw only the start of this script.
function Update-EditorLock {
    $lockPath = Join-Path $root 'Logs\Agents\editor-lock.json'
    try {
        if (-not (Test-Path $lockPath)) { return }
        $lock = Get-Content $lockPath -Raw | ConvertFrom-Json
        $lock.last = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        $lock | ConvertTo-Json | Out-File $lockPath -Encoding utf8
    } catch { }
}

function Save-History {
    $sorted = [ordered]@{}
    foreach ($k in ($history.Keys | Sort-Object)) { $sorted[$k] = $history[$k] }
    $sorted | ConvertTo-Json -Depth 4 | Out-File $historyPath -Encoding utf8
}

function Record([string]$name, $results) {
    $failed = @($results | Where-Object { $_.status -ne 'Passed' -and $_.status -ne 'Skipped' })
    $streak = 0
    if ($history.ContainsKey($name)) { $streak = [int]$history[$name].passStreak }
    $result = 'Passed'
    if ($failed.Count -gt 0) { $result = 'Failed'; $streak = 0 } else { $streak++ }
    $history[$name] = [pscustomobject]@{
        lastRun    = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        lastResult = $result
        tests      = @($results).Count
        passStreak = $streak
    }
    Write-Host ("{0,-6} {1,-28} {2} tests" -f $result.ToUpperInvariant(), $name, @($results).Count)
    foreach ($r in $failed) {
        $message = "$($r.message)".Trim() -replace '\s+', ' '
        if ($message.Length -gt 400) { $message = $message.Substring(0, 400) }
        Write-Host "       $($r.fullName): $message"
    }
    return $failed.Count
}

function Read-Results([string]$text) {
    $start = $text.IndexOf('{')
    if ($start -lt 0) { return [pscustomobject]@{ status = 'error'; message = "no answer from the editor (compiling, or unsaved changes?) $($text.Trim())" } }
    $json = $text.Substring($start) | ConvertFrom-Json
    if ($json.result) { $json = $json.result }
    return $json
}

$failures = 0
foreach ($name in $plan.Keys) {
    $mode = Get-Mode $name
    if ($mode -eq 'playmode' -and $SkipPlayMode) { continue }
    if ($mode -eq 'editor') {
        $json = Read-Results (Invoke-Unity @('test', 'run', '--mode', 'editor', '--filter', $name, '--timeout', "$TimeoutSeconds"))
    } else {
        $started = Invoke-Unity @('test', 'run', '--mode', 'playmode', '--async-tests', 'true', '--filter', $name, '--timeout', "$TimeoutSeconds")
        if ($started -match 'unsaved changes') { throw "The editor has unsaved changes; save or discard them first.`n$($started.Trim())" }
        $begun = Get-Date
        $deadline = $begun.AddSeconds($TimeoutSeconds)
        do {
            Start-Sleep -Seconds 3
            Update-EditorLock
            $json = Read-Results (Invoke-Unity @('test', 'status'))
            # Right after the start the editor may not have the run yet.
            $waiting = $json.status -eq 'running' -or ($json.status -eq 'no_tests' -and (Get-Date) -lt $begun.AddSeconds(30))
        } while ($waiting -and (Get-Date) -lt $deadline)
    }
    if ($json.status -ne 'completed' -or $null -eq $json.results -or @($json.results).Count -eq 0) {
        Write-Host ("NO RUN {0,-28} {1} {2}" -f $name, $json.status, $json.message)
        $failures++
        continue
    }
    $failures += Record $name $json.results
    Save-History
}
if ($failures -gt 0) { exit 1 }
