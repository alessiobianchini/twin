<#
.SYNOPSIS
  Stops what scripts/up.ps1 started. Your data (volume twin-postgres) is kept unless you pass -RemoveData.
.PARAMETER TelegramOnly
  Stop only the Telegram bot.
.PARAMETER BrainOnly
  Stop only the native Brain, for example to start it again with new settings or code.
.PARAMETER RemoveData
  Also deletes the volume with the database: memory, persona, conversations. Cannot be undone.
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param([switch]$RemoveData, [switch]$TelegramOnly, [switch]$BrainOnly)

# Continue, not Stop: in Windows PowerShell 5.1 a native command that writes to stderr (podman: 'looking up compose provider failed') would end the script. Exit codes are checked explicitly.
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$rt = $null
foreach ($candidate in 'docker', 'podman') { if (Get-Command $candidate -ErrorAction SilentlyContinue) { $rt = $candidate; break } }

# The keeper goes first, or it would start the service again.
function Stop-Tree($id) {
  $children = Get-CimInstance Win32_Process -Filter "ParentProcessId=$id"
  Stop-Process -Id $id -Force -ErrorAction SilentlyContinue
  foreach ($child in $children) { Stop-Tree $child.ProcessId }
}

# A native service: only the process recorded by up.ps1, never another dotnet.
function Stop-Native($pidName, $project, $label) {
  $pidFile = Join-Path $root ".twin/$pidName.pid"
  if (-not (Test-Path $pidFile)) { return }
  $servicePid = [int](Get-Content $pidFile)
  $launcher = Get-CimInstance Win32_Process -Filter "ProcessId=$servicePid" -ErrorAction SilentlyContinue
  if ($launcher -and $launcher.CommandLine -match [regex]::Escape($project)) {
    Stop-Tree $servicePid
    Write-Host "Stopped the native $label."
  }
  Remove-Item $pidFile -Force
}

if ($BrainOnly) {
  Stop-Native 'brain' 'Twin.Brain' 'Brain'
  return
}
Stop-Native 'telegram' 'Twin.Telegram' 'Telegram bot'
if ($TelegramOnly) {
  if ($rt) {
    & $rt container inspect twin-telegram *> $null
    if ($LASTEXITCODE -eq 0) { & $rt rm -f twin-telegram | Out-Null; Write-Host 'Removed container twin-telegram.' }
  }
  return
}
Stop-Native 'brain' 'Twin.Brain' 'Brain'

if ($rt) {
  & $rt compose version *> $null
  if ($LASTEXITCODE -eq 0 -and (Test-Path (Join-Path $root 'docker-compose.yml'))) {
    $running = & $rt compose ps -q 2>$null
    if ($running) { & $rt compose down; Write-Host 'Stopped the compose services.' }
  }
  foreach ($name in 'twin-telegram', 'twin-brain', 'twin-productivity', 'twin-searxng', 'twin-postgres') {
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
