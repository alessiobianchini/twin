<#
.SYNOPSIS
  Stops what scripts/up.ps1 started. Your data (volume twin-postgres) is kept unless you pass -RemoveData.
.PARAMETER RemoveData
  Also deletes the volume with the database: memory, persona, conversations. Cannot be undone.
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param([switch]$RemoveData)

# Continue, not Stop: in Windows PowerShell 5.1 a native command that writes to stderr (podman: 'looking up compose provider failed') would end the script. Exit codes are checked explicitly.
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$rt = $null
foreach ($candidate in 'docker', 'podman') { if (Get-Command $candidate -ErrorAction SilentlyContinue) { $rt = $candidate; break } }

# The native Brain: only the process recorded by up.ps1, never another dotnet.
$pidFile = Join-Path $root '.twin/brain.pid'
if (Test-Path $pidFile) {
  $brainPid = [int](Get-Content $pidFile)
  $launcher = Get-CimInstance Win32_Process -Filter "ProcessId=$brainPid" -ErrorAction SilentlyContinue
  if ($launcher -and $launcher.CommandLine -match 'Twin\.Brain') {
    Get-CimInstance Win32_Process -Filter "ParentProcessId=$brainPid" | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Stop-Process -Id $brainPid -Force -ErrorAction SilentlyContinue
    Write-Host 'Stopped the native Brain.'
  }
  Remove-Item $pidFile -Force
}

if ($rt) {
  & $rt compose version *> $null
  if ($LASTEXITCODE -eq 0 -and (Test-Path (Join-Path $root 'docker-compose.yml'))) {
    $running = & $rt compose ps -q 2>$null
    if ($running) { & $rt compose down; Write-Host 'Stopped the compose services.' }
  }
  foreach ($name in 'twin-brain', 'twin-productivity', 'twin-postgres') {
    & $rt container inspect $name *> $null
    if ($LASTEXITCODE -eq 0) { & $rt rm -f $name | Out-Null; Write-Host "Removed container $name." }
  }
  if ($RemoveData -and $PSCmdlet.ShouldProcess('volume twin-postgres', 'delete the database (memory, persona, conversations)')) {
    & $rt volume rm twin-postgres | Out-Null
    Write-Host 'Deleted the volume twin-postgres.'
  } elseif (-not $RemoveData) {
    Write-Host 'Data kept in the volume twin-postgres.'
  }
}
