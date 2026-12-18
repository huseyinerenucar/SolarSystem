<#
.SYNOPSIS
Checks which shell commands Session-Guard.ps1 takes for editor-changing ones. Run it after
changing the matching there: powershell -File Tools/Agents/Test-SessionGuard.ps1
#>
$guard = Join-Path $PSScriptRoot 'Session-Guard.ps1'
$cases = @(
    @('changes', 'cd /c/x && unity command test run --mode editor'),
    @('changes', 'for i in 1; do s=$(unity command script recompile --project-path .); done'),
    @('changes', 'unity command editor.playmode start --project-path .'),
    @('changes', 'unity command script eval --file x.cs --project-path .'),
    @('changes', 'unity command capture game_view --output-path a.png'),
    @('changes', 'powershell -NoProfile -File Tools/Tests/Run-Tests.ps1 -Changed'),
    @('changes', '& "C:/x/unity.exe" command editor.playmode start'),
    @('changes', "git status`nunity command test run --mode playmode"),
    @('changes', '& "C:\Program Files\Unity\Hub\Editor\6000.5.6f1\Editor\Unity.exe" -batchmode -quit -projectPath .'),
    @('reads', 'git commit -m "hooks run Run-Tests.ps1 and unity command test run"'),
    @('reads', 'echo "unity command capture game_view"'),
    @('reads', 'grep -n "unity command script eval" CLAUDE.md'),
    @('reads', 'unity command test status --project-path .'),
    @('reads', 'unity command editor status --project-path .'),
    @('reads', 'unity command console get --since 10 --level error'),
    @('reads', 'unity command script recompile_status --project-path .'),
    @('reads', 'powershell -File Tools/Tests/Run-Tests.ps1 -Changed -List')
)
$failed = 0
foreach ($case in $cases) {
    $got = & $guard -Classify $case[1]
    if ($got -ne $case[0]) {
        $failed++
        Write-Host "FAIL  expected $($case[0]), got $got : $($case[1])"
    }
}
Write-Host "$($cases.Count - $failed) of $($cases.Count) cases pass"
if ($failed -gt 0) { exit 1 }
