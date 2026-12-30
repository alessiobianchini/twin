<#
.SYNOPSIS
  Runs one native Twin service and starts it again when it ends. Started by scripts/up.ps1, stopped by scripts/down.ps1.
.DESCRIPTION
  Does for the native Brain and Telegram bot what `--restart unless-stopped` does for the containers. The first new try comes
  after 5 seconds, then the wait doubles up to one minute; a run that lasted ten minutes starts the count again.
  Settings come from the environment, which the service inherits. Restarts are written to .twin/<Name>.restarts.log.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Project)

$root = Split-Path -Parent $PSScriptRoot
$stateDir = Join-Path $root '.twin'
$wait = 5
while ($true) {
  # Start-Process empties the log files: keep those of the previous run, which say why it ended.
  foreach ($extension in 'log', 'err') {
    $file = Join-Path $stateDir "$Name.$extension"
    if ((Test-Path $file) -and (Get-Item $file).Length -gt 0) { Move-Item $file (Join-Path $stateDir "$Name.previous.$extension") -Force }
  }
  $started = Get-Date
  $service = Start-Process dotnet -ArgumentList 'run', '--project', $Project, '--no-launch-profile', '-c', 'Release' `
    -WorkingDirectory $root -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput (Join-Path $stateDir "$Name.log") -RedirectStandardError (Join-Path $stateDir "$Name.err")
  if ($service) {
    $null = $service.Handle # without it Windows PowerShell does not know the exit code
    $service.WaitForExit()
  }
  if (((Get-Date) - $started).TotalMinutes -ge 10) { $wait = 5 }
  Add-Content (Join-Path $stateDir "$Name.restarts.log") "$(Get-Date -Format s) ended with code $($service.ExitCode), starting again in $wait s"
  Start-Sleep $wait
  $wait = [Math]::Min($wait * 2, 60)
}
