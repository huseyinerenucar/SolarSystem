<#
.SYNOPSIS
Compiles the project's own assemblies without Unity, from any checkout (a git worktree included).

.DESCRIPTION
Unity can open a project folder only once, and a worktree has no Library (the main one is ~26 GB),
so parallel agents cannot run Unity in their worktrees. This script gives them a compile check in
seconds instead: it takes the .csproj files Unity generated in the main checkout (references,
defines, analyzers), points their sources at the files under -Root, replaces references to package
projects with the DLLs in the main checkout's Library/ScriptAssemblies, and runs `dotnet build`.

It checks C# compilation only. Tests, shaders, scenes and assets still need the Unity editor in the
main checkout (see docs/paralel-calisma.md).

.EXAMPLE
pwsh Tools/Agents/Compile-Check.ps1                       # this checkout, all four assemblies
pwsh Tools/Agents/Compile-Check.ps1 -Root .claude/worktrees/x -Assemblies SolarSystem
#>
param(
    [string]$Root = (Get-Location).Path,
    [string[]]$Assemblies = @('SolarSystem', 'SolarSystem.Editor', 'SolarSystem.Tests.EditMode', 'SolarSystem.Tests.PlayMode'),
    [string]$MainCheckout = ''
)
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path $Root).Path
# `powershell -File` passes an array as one string: accept "A,B" and "A B" too.
$Assemblies = @($Assemblies | ForEach-Object { $_ -split '[,\s]+' } | Where-Object { $_ })

# The main checkout is the one whose .git is a directory; it holds the generated csproj and Library.
if (-not $MainCheckout) {
    $common = (& git -C $Root rev-parse --path-format=absolute --git-common-dir).Trim()
    $MainCheckout = Split-Path $common -Parent
}
$MainCheckout = (Resolve-Path $MainCheckout).Path
$scriptAssemblies = Join-Path $MainCheckout 'Library\ScriptAssemblies'
if (-not (Test-Path $scriptAssemblies)) { throw "No Library/ScriptAssemblies in ${MainCheckout}: open the project in Unity once." }

$own = @('SolarSystem', 'SolarSystem.Editor', 'SolarSystem.Tests.EditMode', 'SolarSystem.Tests.PlayMode')
# Pull in project references among our own assemblies.
$deps = @{ 'SolarSystem.Editor' = @('SolarSystem'); 'SolarSystem.Tests.EditMode' = @('SolarSystem', 'SolarSystem.Editor'); 'SolarSystem.Tests.PlayMode' = @('SolarSystem') }
$wanted = [System.Collections.Generic.List[string]]::new()
foreach ($a in $Assemblies) { foreach ($d in @($deps[$a]) + $a) { if ($d -and -not $wanted.Contains($d)) { $wanted.Add($d) } } }

$out = Join-Path $Root 'Temp\CompileCheck'
New-Item -ItemType Directory -Force $out | Out-Null

# Folders that hold an .asmdef: a file belongs to the nearest one above it.
$asmdefDirs = Get-ChildItem (Join-Path $Root 'Assets') -Recurse -Filter *.asmdef -File |
    ForEach-Object { [pscustomobject]@{ Name = (Get-Content $_.FullName -Raw | ConvertFrom-Json).name; Dir = $_.DirectoryName } }

function Get-Sources([string]$name) {
    $mine = $asmdefDirs | Where-Object Name -eq $name
    if (-not $mine) { throw "No $name.asmdef under $Root/Assets" }
    $others = $asmdefDirs | Where-Object { $_.Name -ne $name -and $_.Dir.StartsWith($mine.Dir + '\') } | ForEach-Object Dir
    Get-ChildItem $mine.Dir -Recurse -Filter *.cs -File | Where-Object {
        $f = $_.FullName; -not ($others | Where-Object { $f.StartsWith($_ + '\') })
    } | ForEach-Object FullName
}

foreach ($name in $wanted) {
    $src = Join-Path $MainCheckout "$name.csproj"
    if (-not (Test-Path $src)) { throw "Missing ${src}: in Unity, Preferences > External Tools > Regenerate project files." }
    $xml = Get-Content $src -Raw
    $xml = [regex]::Replace($xml, '\s*<Compile Include="[^"]*" />', '')
    $xml = [regex]::Replace($xml, '<ProjectReference Include="([^"]+)\.csproj" />', {
        param($m) $ref = $m.Groups[1].Value
        if ($own -contains $ref) { "<ProjectReference Include=""$out\$ref.csproj"" />" }
        else { "<Reference Include=""$ref""><HintPath>$scriptAssemblies\$ref.dll</HintPath><Private>False</Private></Reference>" }
    })
    # Relative paths in the generated file (outputs, hint paths) are relative to the main checkout.
    $xml = $xml -replace '<BaseIntermediateOutputPath>Temp\\obj\\', "<BaseIntermediateOutputPath>$out\obj\"
    $xml = $xml -replace '<OutputPath>Temp\\bin\\Debug\\</OutputPath>', "<OutputPath>$out\bin\</OutputPath>"
    $xml = $xml -replace '<HintPath>(?![A-Za-z]:)([^<]+)</HintPath>', "<HintPath>$MainCheckout\`$1</HintPath>"
    $items = (Get-Sources $name | ForEach-Object { "    <Compile Include=""$([System.Security.SecurityElement]::Escape($_))"" />" }) -join "`n"
    $xml = $xml -replace '</Project>\s*$', "  <ItemGroup>`n$items`n  </ItemGroup>`n</Project>`n"
    Set-Content -Path (Join-Path $out "$name.csproj") -Value $xml -Encoding utf8
}

$failed = $false
foreach ($name in $Assemblies) {
    $log = & dotnet build (Join-Path $out "$name.csproj") -nologo -v q -clp:NoSummary 2>&1
    $errors = $log | Where-Object { $_ -match ': error ' } | Sort-Object -Unique
    if ($LASTEXITCODE -ne 0 -or $errors) {
        $failed = $true
        Write-Output "FAIL $name"
        if ($errors) { $errors | ForEach-Object { Write-Output "  $_" } } else { $log | Select-Object -Last 20 | ForEach-Object { Write-Output "  $_" } }
    } else { Write-Output "OK   $name" }
}
if ($failed) { exit 1 }
