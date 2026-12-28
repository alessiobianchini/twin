<#
.SYNOPSIS
  Backs up Twin's databases (memory, persona, conversations, audit, linked accounts) to dated files.
.DESCRIPTION
  Dumps `twindb` (the Brain) and `productivitydb` (linked mail/calendar accounts) from the running Postgres container with
  pg_dump in custom format. API keys are not in the database, so they are not in the backup; the OAuth tokens are, encrypted
  with TOKEN_ENCRYPTION_KEY from .env: keep that key too (a restore on another machine needs it), but never in the same place
  as the dumps. The files contain your memory in clear text: store them on an encrypted disk.
.PARAMETER OutDir
  Where to write (default: backups/ next to the repository, which is git-ignored).
.PARAMETER Keep
  How many backups to keep per database (default 14); older ones are deleted. 0 keeps all.
.PARAMETER Container
  The Postgres container (default: twin-postgres, or the compose one).
#>
[CmdletBinding()]
param([string]$OutDir, [int]$Keep = 14, [string]$Container)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root 'backups' }
function Fail($m) { Write-Host "error: $m" -ForegroundColor Red; exit 1 }

$rt = $null
foreach ($candidate in 'docker', 'podman') { if (Get-Command $candidate -ErrorAction SilentlyContinue) { $rt = $candidate; break } }
if (-not $rt) { Fail 'neither docker nor podman is installed.' }
if (-not $Container) {
  foreach ($name in 'twin-postgres', 'twin-postgres-1') {
    if ((& $rt ps --filter "name=^$name$" --format '{{.Names}}') -eq $name) { $Container = $name; break }
  }
}
if (-not $Container) { Fail 'the Postgres container is not running (start Twin with scripts/up.ps1).' }

New-Item -ItemType Directory -Force $OutDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$failed = $false
foreach ($db in 'twindb', 'productivitydb') {
  $exists = (& $rt exec $Container psql -U postgres -tAc "select 1 from pg_database where datname='$db'" 2>$null | Out-String).Trim() -eq '1'
  if (-not $exists) { Write-Host "skipped $db (does not exist yet)"; continue }
  $remote = "/tmp/$db-$stamp.dump"
  & $rt exec $Container pg_dump -U postgres -Fc -f $remote $db
  if ($LASTEXITCODE -ne 0) { Write-Host "error: pg_dump of $db failed" -ForegroundColor Red; $failed = $true; continue }
  # A dump that cannot be read back is not a backup: list its contents before trusting it.
  & $rt exec $Container pg_restore -l $remote *> $null
  $readable = ($LASTEXITCODE -eq 0)
  $local = Join-Path $OutDir "$db-$stamp.dump"
  # `cp` reads a drive letter ("C:\...") as a container name: copy to a relative path from inside the folder.
  Push-Location $OutDir
  & $rt cp "${Container}:$remote" ".\$db-$stamp.dump"
  Pop-Location
  & $rt exec $Container rm -f $remote | Out-Null
  if (-not $readable -or -not (Test-Path $local) -or (Get-Item $local).Length -eq 0) { Write-Host "error: the dump of $db is unreadable or could not be copied" -ForegroundColor Red; $failed = $true; continue }
  Write-Host ("backup: {0} ({1:N0} KB)" -f $local, ((Get-Item $local).Length / 1KB))
  if ($Keep -gt 0) {
    Get-ChildItem $OutDir -Filter "$db-*.dump" | Sort-Object Name -Descending | Select-Object -Skip $Keep | Remove-Item -Force
  }
}
if ($failed) { exit 1 }
