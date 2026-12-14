<#
.SYNOPSIS
Creates a git worktree for one parallel task: .claude/worktrees/<Name> on branch agent/<Name>.

.DESCRIPTION
Git LFS files stay as pointers (GIT_LFS_SKIP_SMUDGE): the textures are ~1.7 GB and code tasks do not
need them, and the disk has little room. The worktree has no Library, so Unity cannot open it; use
Tools/Agents/Compile-Check.ps1 there and run tests in the main checkout after merging.

Prints the worktree path.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9][a-z0-9-]*$')][string]$Name,
    [string]$Base = 'HEAD'
)
. "$PSScriptRoot\Common.ps1"
$path = Join-Path $MainCheckout ".claude\worktrees\$Name"
$branch = "agent/$Name"
if (Test-Path $path) { Write-Output $path; return }
$env:GIT_LFS_SKIP_SMUDGE = '1'
try {
    $ErrorActionPreference = 'Continue'
    & git -C $MainCheckout worktree add -b $branch $path $Base 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { & git -C $MainCheckout worktree add $path $branch 2>&1 | Out-Null }
    if ($LASTEXITCODE -ne 0) { throw "git worktree add failed for $path" }
} finally { Remove-Item Env:GIT_LFS_SKIP_SMUDGE -ErrorAction SilentlyContinue }
# Keep LFS pointers on later checkouts in this worktree too.
& git -C $path config --worktree lfs.fetchexclude '*' 2>$null
Write-Output $path
