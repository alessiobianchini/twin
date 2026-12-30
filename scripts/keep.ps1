<#
.SYNOPSIS
  Runs one native Twin service and starts it again when it ends. Started by scripts/up.ps1, stopped by scripts/down.ps1.
.DESCRIPTION
  Does for the native Brain and Telegram bot what `--restart unless-stopped` does for the containers. The first new try comes
  after 5 seconds, then the wait doubles up to one minute; a run that lasted ten minutes starts the count again.
  A service that runs but gives no sign of life four times in a row is stopped and started again: it does not answer at
  -HealthUrl (any answer will do: "unhealthy" because the database is down is not cured by a restart), or -HeartbeatFile gets
  old. A new service has five minutes to give the first one.
  Settings come from the environment, which the service inherits. Restarts are written to .twin/<Name>.restarts.log.
.PARAMETER Program
  With -Arguments, -StateDir, -CheckSeconds and -GraceSeconds: for the tests, which keep a fake service.
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Project,
  [string]$HealthUrl, [string]$HeartbeatFile, [int]$CheckSeconds = 30, [int]$GraceSeconds = 300,
  [string]$StateDir, [string]$Program = 'dotnet', [string]$Arguments
)

$root = Split-Path -Parent $PSScriptRoot
if (-not $StateDir) { $StateDir = Join-Path $root '.twin' }
if (-not $Arguments) { $Arguments = "run --project $Project --no-launch-profile -c Release" }
# Only Windows PowerShell has windows to hide: elsewhere the parameter is an error.
$window = if ($env:OS -eq 'Windows_NT') { @{ WindowStyle = 'Hidden' } } else { @{} }
$ProgressPreference = 'SilentlyContinue'

function Test-Alive {
  if ($HealthUrl) {
    try { $null = Invoke-WebRequest $HealthUrl -UseBasicParsing -TimeoutSec 10 } catch { if (-not $_.Exception.Response) { return $false } }
  }
  if ($HeartbeatFile) {
    $file = Get-Item -LiteralPath $HeartbeatFile -ErrorAction SilentlyContinue
    if (-not $file -or ((Get-Date) - $file.LastWriteTime).TotalSeconds -gt 3 * $CheckSeconds) { return $false }
  }
  return $true
}

# Returns when the service has ended, by itself or because it was stopped here; says why.
function Wait-Service($service, $started) {
  $silent = 0
  $seen = $false
  while (-not $service.WaitForExit($CheckSeconds * 1000)) {
    if (-not ($HealthUrl -or $HeartbeatFile)) { continue }
    if (Test-Alive) { $silent = 0; $seen = $true; continue }
    # Counted, not timed: after the PC slept, the first check finds everything old.
    $silent++
    if ($silent -ge 4 -and ($seen -or ((Get-Date) - $started).TotalSeconds -ge $GraceSeconds)) {
      # The service is a child of `dotnet run`, so the whole tree goes.
      if ($env:OS -eq 'Windows_NT') { taskkill /T /F /PID $service.Id *> $null } else { $service.Kill($true) }
      $null = $service.WaitForExit(10000)
      return 'gave no sign of life and was stopped'
    }
  }
  return "ended with code $($service.ExitCode)"
}

$wait = 5
while ($true) {
  if ($HeartbeatFile) { Remove-Item -LiteralPath $HeartbeatFile -Force -ErrorAction SilentlyContinue }
  # Start-Process empties the log files: keep those of the previous run, which say why it ended.
  foreach ($extension in 'log', 'err') {
    $file = Join-Path $stateDir "$Name.$extension"
    if ((Test-Path $file) -and (Get-Item $file).Length -gt 0) { Move-Item $file (Join-Path $stateDir "$Name.previous.$extension") -Force }
  }
  $started = Get-Date
  $service = Start-Process $Program -ArgumentList $Arguments @window -WorkingDirectory $root -PassThru `
    -RedirectStandardOutput (Join-Path $stateDir "$Name.log") -RedirectStandardError (Join-Path $stateDir "$Name.err")
  $why = 'could not be started'
  if ($service) {
    $null = $service.Handle # without it Windows PowerShell does not know the exit code
    $why = Wait-Service $service $started
  }
  if (((Get-Date) - $started).TotalMinutes -ge 10) { $wait = 5 }
  Add-Content (Join-Path $stateDir "$Name.restarts.log") "$(Get-Date -Format s) $why, starting again in $wait s"
  Start-Sleep $wait
  $wait = [Math]::Min($wait * 2, 60)
}
