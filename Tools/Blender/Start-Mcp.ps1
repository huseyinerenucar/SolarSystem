<#
.SYNOPSIS
Starts a Blender session that the `blender` MCP server can talk to (port 9876), unless one is already listening.

.DESCRIPTION
Default: a headless session (`--background --command blender_mcp`). It starts in about half a second, keeps
the scene between calls and keeps compiled EEVEE shaders, so a second render takes ~0.1 s instead of ~11 s.
-Gui opens the Blender window instead, for work the user wants to watch or that needs the viewport
(screenshot and jump_to tools, deferred results).
-Stop ends the session this script started.

`--online-mode` applies to this launch only: the add-on refuses to serve without it. The server binds to localhost.
#>
param(
    [string]$Blend,
    [switch]$Gui,
    [switch]$Stop,
    [int]$Port = 9876,
    [string]$Blender = "C:/Users/admin/AppData/Local/Programs/Blender/blender-5.2.5-windows-x64/blender.exe"
)

$pidFile = Join-Path $env:TEMP "blender-mcp-$Port.pid"

function Test-Port {
    $client = New-Object Net.Sockets.TcpClient
    try { $client.Connect('127.0.0.1', $Port); return $true } catch { return $false } finally { $client.Close() }
}

if ($Stop) {
    if (Test-Path $pidFile) {
        $id = [int](Get-Content $pidFile)
        $process = Get-Process -Id $id -ErrorAction SilentlyContinue
        if ($process -and $process.ProcessName -eq 'blender') { Stop-Process -Id $id -Force; "Stopped Blender $id." }
        Remove-Item $pidFile
    } else { "No session started by this script." }
    return
}

if (Test-Port) { "Blender MCP is already listening on port $Port."; return }

$arguments = @()
if ($Gui) {
    $arguments += '--online-mode'
    if ($Blend) { $arguments += "`"$Blend`"" }
    $arguments += '--python-expr', '"import bpy; bpy.app.timers.register(lambda: bpy.ops.blmcp.server_start() and None, first_interval=1.0)"'
    $process = Start-Process $Blender -ArgumentList $arguments -PassThru
} else {
    $arguments += '--background', '--online-mode'
    if ($Blend) { $arguments += "`"$Blend`"" }
    $arguments += '--command', 'blender_mcp', '--port', $Port
    $process = Start-Process $Blender -ArgumentList $arguments -PassThru -WindowStyle Hidden
}
Set-Content $pidFile $process.Id

$watch = [Diagnostics.Stopwatch]::StartNew()
while ($watch.Elapsed.TotalSeconds -lt 30) {
    if (Test-Port) { "Blender MCP ready on port $Port after $($watch.ElapsedMilliseconds) ms (pid $($process.Id))."; return }
    if ($process.HasExited) { throw "Blender exited with code $($process.ExitCode) before the server started." }
    Start-Sleep -Milliseconds 100
}
throw "Blender started (pid $($process.Id)) but port $Port did not open in 30 s."
