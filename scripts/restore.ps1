<#
.SYNOPSIS
  Restores a dump made by scripts/backup.ps1 into Postgres.
.DESCRIPTION
  Restores into the database named by -Database (default: the one in the file name). Existing objects with the same names are
  replaced, so stop the Brain first (scripts/down.ps1 keeps the Postgres volume but removes the containers; or stop only the
  Brain) and use -Database with another name to try a restore without touching the live data.
.PARAMETER File
  The .dump file.
.PARAMETER Database
  Target database; created if missing.
.PARAMETER Container
  The Postgres container (default: twin-postgres, or the compose one).
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param([Parameter(Mandatory = $true)][string]$File, [string]$Database, [string]$Container)

$ErrorActionPreference = 'Continue'
function Fail($m) { Write-Host "error: $m" -ForegroundColor Red; exit 1 }
if (-not (Test-Path $File)) { Fail "file not found: $File" }
if (-not $Database) {
  if ((Split-Path -Leaf $File) -match '^(?<db>[a-z0-9_]+)-\d{8}-\d{6}\.dump$') { $Database = $Matches['db'] } else { Fail 'pass -Database (the name is not in the file name).' }
}
if ($Database -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') { Fail 'the database name may only have letters, digits and underscores.' }

$rt = $null
foreach ($candidate in 'docker', 'podman') { if (Get-Command $candidate -ErrorAction SilentlyContinue) { $rt = $candidate; break } }
if (-not $rt) { Fail 'neither docker nor podman is installed.' }
if (-not $Container) {
  foreach ($name in 'twin-postgres', 'twin-postgres-1') {
    if ((& $rt ps --filter "name=^$name$" --format '{{.Names}}') -eq $name) { $Container = $name; break }
  }
}
if (-not $Container) { Fail 'the Postgres container is not running.' }

if (-not $PSCmdlet.ShouldProcess("database $Database", "restore $File (replaces what it contains)")) { return }

$remote = "/tmp/restore-$([guid]::NewGuid().ToString('N')).dump"
# `cp` into a container fails on Windows paths, and PowerShell 5.1 corrupts binary pipes: let cmd.exe feed the file to the container.
$full = (Resolve-Path $File).Path
cmd /c "`"$rt`" exec -i $Container sh -c `"cat > $remote`" < `"$full`""
if ($LASTEXITCODE -ne 0) { Fail 'could not copy the file into the container.' }
try {
  $exists = (& $rt exec $Container psql -U postgres -tAc "select 1 from pg_database where datname='$Database'" | Out-String).Trim() -eq '1'
  if (-not $exists) {
    & $rt exec $Container createdb -U postgres $Database
    if ($LASTEXITCODE -ne 0) { Fail "could not create $Database." }
  }
  # The dump carries CREATE EXTENSION vector; the image provides it.
  & $rt exec $Container pg_restore -U postgres --clean --if-exists --no-owner -d $Database $remote
  if ($LASTEXITCODE -ne 0) { Fail 'pg_restore reported errors: check the output above before trusting the result.' }
} finally {
  & $rt exec $Container rm -f $remote | Out-Null
}
Write-Host "restored $File into $Database."
