<#
.SYNOPSIS
    Starts the web app and the mobile bundler together.

.DESCRIPTION
    One command for the whole stack:

      * the .NET server on http://localhost:5002 — this serves both the Blazor
        web app and the API the mobile app talks to
      * `adb reverse` for any attached emulator or USB device, so the phone's
        own localhost:5002 reaches this machine
      * Metro on http://localhost:8081 for the mobile app

    The server runs in the background and Metro in the foreground, so Ctrl+C
    stops Metro and this script then shuts the server down with it.

.PARAMETER WebOnly
    Start only the .NET server. Useful while the mobile app cannot run.

.PARAMETER MobileOnly
    Start only Metro, assuming the server is already running elsewhere.

.EXAMPLE
    .\start.ps1
.EXAMPLE
    .\start.ps1 -WebOnly
#>
[CmdletBinding()]
param(
    [switch]$WebOnly,
    [switch]$MobileOnly,
    [int]$ServerPort = 5002,
    [int]$MetroPort = 8081
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$serverDir = Join-Path $root 'AssetManagement\Server'
$mobileDir = Join-Path $root 'Mobile'
$secretsFile = Join-Path $root 'secrets.local.env'
$serverJob = $null

# Secrets come from the environment, never from appsettings — the same arrangement production uses
# via a systemd EnvironmentFile. The server refuses to start without ExternalApi__Jwt__Key, so load
# them here and say plainly what is missing rather than letting it die with a stack trace.
$secrets = @{}
if (Test-Path $secretsFile) {
    Get-Content $secretsFile | ForEach-Object {
        if ($_ -match '^\s*([^#=][^=]*)=(.*)$') {
            $name = $matches[1].Trim()
            $value = $matches[2].Trim()
            $secrets[$name] = $value
            Set-Item -Path "Env:$name" -Value $value
        }
    }
}

if (-not $secrets.ContainsKey('ExternalApi__Jwt__Key')) {
    Write-Host "`nMissing $secretsFile (or it has no ExternalApi__Jwt__Key)." -ForegroundColor Yellow
    Write-Host "The server will not start without it. Create the file with:" -ForegroundColor Yellow
    Write-Host "  ExternalApi__Jwt__Key=<48+ random chars>" -ForegroundColor DarkGray
    Write-Host "  ExternalApi__DefaultApiKey=<same value as EXPO_PUBLIC_ASSET_MGMT_API_KEY in Mobile/.env>`n" -ForegroundColor DarkGray
    throw "secrets.local.env is required"
}

function Write-Step($text) { Write-Host "`n>> $text" -ForegroundColor Cyan }
function Write-Note($text) { Write-Host "   $text" -ForegroundColor DarkGray }

function Stop-Everything {
    if ($script:serverJob) {
        Write-Step 'Stopping the server'
        Stop-Job $script:serverJob -ErrorAction SilentlyContinue
        Remove-Job $script:serverJob -Force -ErrorAction SilentlyContinue
        # dotnet run spawns the app as a child, which outlives the job.
        Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.CommandLine -like "*AssetManagement.Server*" } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    }
}

# Free a port left held by a previous run, so a restart does not fail on "address in use".
function Clear-Port($port) {
    Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue |
        ForEach-Object { Stop-Process -Id $_.OwningProcess -Force -ErrorAction SilentlyContinue }
}

try {
    # ---------------------------------------------------------------- web
    if (-not $MobileOnly) {
        Clear-Port $ServerPort

        Write-Step "Starting the server on http://localhost:$ServerPort"
        $script:serverJob = Start-Job -ScriptBlock {
            param($dir, $port)
            Set-Location $dir
            dotnet run --urls "http://localhost:$port" 2>&1
        } -ArgumentList $serverDir, $ServerPort

        # Wait for it to answer rather than guessing at a sleep.
        $ready = $false
        foreach ($i in 1..60) {
            Start-Sleep -Seconds 2
            try {
                Invoke-WebRequest "http://localhost:$ServerPort/" -UseBasicParsing -TimeoutSec 3 | Out-Null
                $ready = $true; break
            } catch {
                # A 401/404 still means it is listening.
                if ($_.Exception.Response) { $ready = $true; break }
            }
            if ($script:serverJob.State -eq 'Failed') { break }
        }

        if ($ready) {
            Write-Host "   web app  ->  http://localhost:$ServerPort" -ForegroundColor Green
        } else {
            Write-Host '   Server did not answer. Its output:' -ForegroundColor Yellow
            Receive-Job $script:serverJob | Select-Object -Last 20
        }
    }

    if ($WebOnly) {
        Write-Step 'Web only. Ctrl+C to stop.'
        while ($true) {
            Receive-Job $script:serverJob
            Start-Sleep -Seconds 2
        }
    }

    # ---------------------------------------------------------------- mobile
    $adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'
    if (Test-Path $adb) {
        $devices = (& $adb devices 2>$null | Select-String -Pattern '\tdevice$')
        if ($devices) {
            # Points the device's own localhost at this machine, so the app's
            # configured http://localhost:5002 resolves without editing .env.
            & $adb reverse "tcp:$ServerPort" "tcp:$ServerPort" 2>$null | Out-Null
            & $adb reverse "tcp:$MetroPort" "tcp:$MetroPort" 2>$null | Out-Null
            Write-Note "adb reverse set up for $($devices.Count) device(s)"
        } else {
            Write-Note 'No emulator or device attached — skipping adb reverse.'
        }
    }

    Clear-Port $MetroPort
    Write-Step "Starting Metro on http://localhost:$MetroPort"
    Write-Host '   Press Ctrl+C to stop both.' -ForegroundColor DarkGray

    Set-Location $mobileDir
    npx expo start --port $MetroPort
}
finally {
    Stop-Everything
    Set-Location $root
}
