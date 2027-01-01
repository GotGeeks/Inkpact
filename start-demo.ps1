#requires -Version 7
<#
.SYNOPSIS
Starts Inkpact from this folder, filled with made-up notes, and opens a menu beside it.

.DESCRIPTION
Starts the database in Docker, and then opens Windows Terminal with three panes: a menu, the server and the web client.
Needs Docker, the .NET SDK, Node and pnpm (see .github/CONTRIBUTING.md). Without Windows Terminal, the server and the web client
get a window each.

The demo has a database of its own, so what is in your development database stays as it is.

.PARAMETER Dev
Your own development database instead of the demo. Nothing is filled in.

.PARAMETER Fresh
Throws the notes of the demo away first, so that it is as new.

.EXAMPLE
./start-demo.ps1
.EXAMPLE
./start-demo.ps1 -Fresh
.EXAMPLE
./start-demo.ps1 -Dev
#>
[CmdletBinding()]
param(
    [switch]$Dev,
    [switch]$Fresh,
    # What this script starts itself with, in each of its panes.
    [ValidateSet('', 'menu', 'server', 'web')][string]$Pane = '',
    [int]$WebPort = 5173,
    [string]$StopFile = ''
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
# The web client sends /api on to this one (web/vite.config.ts).
$serverPort = 5036
$name = if ($Dev) { 'Inkpact' } else { 'Inkpact demo' }
$database = @('compose', '-f', (Join-Path $root 'deploy/docker-compose.dev.yml'))

function Test-Port([int]$Port) {
    # Vite listens on ::1 only, and the server on both.
    foreach ($address in '127.0.0.1', '::1') {
        $family = [System.Net.IPAddress]::Parse($address).AddressFamily
        $client = [System.Net.Sockets.TcpClient]::new($family)
        try {
            if ($client.ConnectAsync($address, $Port).Wait(200) -and $client.Connected) { return $true }
        } catch {
            # Nobody is there.
        } finally {
            $client.Dispose()
        }
    }
    return $false
}

function Test-Server {
    try {
        return (Invoke-WebRequest "http://localhost:$serverPort/api/health/ready" -TimeoutSec 2 -SkipHttpErrorCheck).StatusCode -eq 200
    } catch {
        return $false
    }
}

# Runs a program in this pane until it ends, or until the menu says to stop. Only what was started here is stopped.
function Invoke-UntilStopped([string]$Program, [string[]]$Arguments, [string]$Folder) {
    $process = Start-Process $Program -ArgumentList $Arguments -WorkingDirectory $Folder -NoNewWindow -PassThru
    while (-not $process.HasExited) {
        if (Test-Path $StopFile) {
            taskkill /PID $process.Id /T /F *> $null
            exit 0
        }
        Start-Sleep -Milliseconds 300
    }
    Write-Host ''
    Write-Host '  This has stopped. What went wrong is above; press Enter to close.' -ForegroundColor Yellow
    [void](Read-Host)
    exit 0
}

# ---- the panes -------------------------------------------------------------------------------------------------------------------

if ($Pane -eq 'server') {
    $launchProfile = if ($Dev) { 'http' } else { 'demo' }
    Invoke-UntilStopped 'dotnet' @('run', '--project', 'server/src/Inkpact.Api', '--launch-profile', $launchProfile) $root
}

if ($Pane -eq 'web') {
    Write-Host "Waiting for the server on localhost:$serverPort. The first time it is built, which takes a minute." -ForegroundColor DarkGray
    while (-not (Test-Server)) {
        if (Test-Path $StopFile) { exit 0 }
        Start-Sleep -Milliseconds 500
    }
    if (-not $Dev) {
        node (Join-Path $root 'web/demo/seed.ts')
        if ($LASTEXITCODE -ne 0) { Write-Warning 'The demo could not be filled. Try again with: ./start-demo.ps1 -Fresh' }
    }
    # Vite itself and not `pnpm dev`: stopping that one can leave Vite behind.
    Invoke-UntilStopped 'node' @('node_modules/vite/bin/vite.js', '--port', $WebPort, '--strictPort') (Join-Path $root 'web')
}

if ($Pane -eq 'menu') {
    $app = "http://localhost:$WebPort"
    $shown = ''
    while ($true) {
        $server = Test-Server
        $web = Test-Port $WebPort
        # Drawn again only when something changed, so that it does not flicker.
        if ($shown -ne "$server $web") {
            $shown = "$server $web"
            Clear-Host
            Write-Host ''
            Write-Host '  Ink' -NoNewline -ForegroundColor White
            Write-Host 'pact' -NoNewline -ForegroundColor Blue
            Write-Host $(if ($Dev) { '' } else { '  demo' }) -ForegroundColor DarkGray
            Write-Host ''
            foreach ($part in @(@('Server', $server, "localhost:$serverPort"), @('Web client', $web, "localhost:$WebPort"))) {
                Write-Host $(if ($part[1]) { '  [+] ' } else { '  [ ] ' }) -NoNewline -ForegroundColor $(if ($part[1]) { 'Green' } else { 'DarkGray' })
                Write-Host $part[0].PadRight(12) -NoNewline
                Write-Host $part[2] -ForegroundColor DarkGray
            }
            Write-Host ''
            Write-Host $(if ($server -and $web) { '  Ready.' } else { '  Starting...' }) -ForegroundColor $(if ($server -and $web) { 'Green' } else { 'Yellow' })
            Write-Host ''
            Write-Host '  [a]  Open the app' -ForegroundColor Green
            if (-not $Dev) { Write-Host '  [p]  Private window, for Sam' -ForegroundColor Green }
            Write-Host '  [v]  Open the folder in VS Code'
            Write-Host '  [q]  Stop and close' -ForegroundColor Red
            Write-Host ''
        }

        $until = (Get-Date).AddSeconds(1)
        while ((Get-Date) -lt $until) {
            if (-not [Console]::KeyAvailable) {
                Start-Sleep -Milliseconds 50
                continue
            }
            switch ([Console]::ReadKey($true).KeyChar) {
                'a' { Start-Process $app }
                # Edge is on every Windows, and this is its own word for a private window.
                'p' { if (-not $Dev) { Start-Process 'msedge' -ArgumentList '--inprivate', $app } }
                'v' { code $root }
                'q' {
                    New-Item $StopFile -ItemType File -Force | Out-Null
                    # Long enough for the other panes to see it.
                    Start-Sleep -Seconds 2
                    Remove-Item $StopFile -ErrorAction SilentlyContinue
                    exit 0
                }
            }
        }
    }
}

# ---- the start ------------------------------------------------------------------------------------------------------------------

if ($Dev -and $Fresh) { throw '-Fresh is only for the demo: it does not touch your development database.' }

foreach ($tool in 'docker', 'dotnet', 'node', 'pnpm') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "$tool is not installed. .github/CONTRIBUTING.md says what Inkpact needs."
    }
}

if (Test-Port $serverPort) {
    throw "Port $serverPort is in use, perhaps by an Inkpact that already runs. Stop that one first."
}
# Another project's Vite may have the usual port.
while (Test-Port $WebPort) { $WebPort++ }

Write-Host "$name`: the packages" -ForegroundColor Cyan
pnpm --dir $root install --frozen-lockfile
if ($LASTEXITCODE -ne 0) { throw 'The packages could not be installed.' }

Write-Host "$name`: the database" -ForegroundColor Cyan
docker @database up -d --wait
if ($LASTEXITCODE -ne 0) { throw 'The database did not start. Is Docker running?' }

if ($Fresh) {
    docker @database exec -T postgres dropdb -U postgres --if-exists --force inkpact_demo
    if ($LASTEXITCODE -ne 0) { throw 'The notes of the demo could not be thrown away.' }
}

$StopFile = Join-Path ([System.IO.Path]::GetTempPath()) "inkpact-$PID.stop"
Remove-Item $StopFile -ErrorAction SilentlyContinue

function Get-PaneCommand([string]$Which) {
    $command = @('pwsh', '-NoLogo', '-NoProfile', '-File', $PSCommandPath, '-Pane', $Which, '-WebPort', $WebPort, '-StopFile', $StopFile)
    if ($Dev) { $command += '-Dev' }
    return $command
}

if (Get-Command wt -ErrorAction SilentlyContinue) {
    # A window of its own: the menu on the left, and beside it the server above the web client.
    $panes = @('-w', 'new', 'new-tab', '--title', $name, '--tabColor', '#4f46e5', '--suppressApplicationTitle', '-d', $root) + (Get-PaneCommand 'menu')
    $panes += @(';', 'split-pane', '-V', '--size', '0.7', '--title', "$name server", '--suppressApplicationTitle', '-d', $root) + (Get-PaneCommand 'server')
    $panes += @(';', 'split-pane', '-H', '--title', "$name web client", '--suppressApplicationTitle', '-d', $root) + (Get-PaneCommand 'web')
    $panes += @(';', 'move-focus', 'left')
    wt @panes
    Write-Host "$name is starting in a new window." -ForegroundColor Green
} else {
    Write-Host 'Windows Terminal is not here, so the server and the web client get a window each.' -ForegroundColor DarkGray
    foreach ($which in 'server', 'web') {
        $command = Get-PaneCommand $which
        # Quoted, because Start-Process puts them in one line and a folder can have a space in its name.
        Start-Process $command[0] -ArgumentList ($command[1..($command.Count - 1)] | ForEach-Object { "`"$_`"" }) -WorkingDirectory $root
    }
    $menu = Get-PaneCommand 'menu'
    & $menu[0] $menu[1..($menu.Count - 1)]
}
