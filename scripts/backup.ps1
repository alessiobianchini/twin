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
  How many of the newest backups to keep per database (default 14). The last one of each of the newest 14 days and 8 weeks
  is kept too; the others are deleted. 0 keeps all.
.PARAMETER CopyTo
  A second folder, better on another disk, that gets a copy of each backup and is thinned out in the same way.
  When it cannot be reached the backup is still made in -OutDir, but the script ends with an error.
.PARAMETER WaitMinutes
  How long to wait for Postgres to start (default 0). The daily task uses it, because it may run right after sign-in.
.PARAMETER DailyAt
  Makes no backup now: registers the Windows task "Twin backup", which makes one every day at this time (for example 13:00),
  or as soon as the PC is on again, with the -OutDir, -Keep and -CopyTo given here.
.PARAMETER Container
  The Postgres container (default: twin-postgres, or the compose one).
#>
[CmdletBinding()]
param([string]$OutDir, [int]$Keep = 14, [string]$Container, [string]$CopyTo, [int]$WaitMinutes = 0, [string]$DailyAt)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root 'backups' }
function Fail($m) { Write-Host "error: $m" -ForegroundColor Red; exit 1 }

if ($DailyAt) {
  if ($CopyTo -and -not (Test-Path -LiteralPath $CopyTo -PathType Container)) { Fail "the folder for the copies does not exist: $CopyTo" }
  $time = [datetime]::MinValue
  if (-not [datetime]::TryParseExact($DailyAt, 'HH:mm', [cultureinfo]::InvariantCulture, 'None', [ref]$time)) { Fail '-DailyAt needs a time such as 13:00.' }
  function Quote($s) { "'" + $s.Replace("'", "''") + "'" }
  $logs = Join-Path $root '.twin'
  New-Item -ItemType Directory -Force $logs | Out-Null
  $command = "& $(Quote $PSCommandPath) -WaitMinutes 10 -Keep $Keep -OutDir $(Quote ([IO.Path]::GetFullPath($OutDir)))"
  if ($CopyTo) { $command += " -CopyTo $(Quote ([IO.Path]::GetFullPath($CopyTo)))" }
  $command += " *> $(Quote (Join-Path $logs 'backup.log')); exit `$LASTEXITCODE"
  $action = New-ScheduledTaskAction -Execute 'powershell.exe' -WorkingDirectory $root -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -Command `"$command`""
  $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 30)
  $task = Register-ScheduledTask -TaskName 'Twin backup' -Action $action -Trigger (New-ScheduledTaskTrigger -Daily -At $time) -Settings $settings -Description 'Daily backup of the databases of Twin.' -Force
  if (-not $task) { Fail 'the task could not be registered.' }
  Write-Host "Twin will be backed up every day at $DailyAt (task 'Twin backup', log in .twin\backup.log)."
  exit 0
}

$rt = $null
foreach ($candidate in 'docker', 'podman') { if (Get-Command $candidate -ErrorAction SilentlyContinue) { $rt = $candidate; break } }
if (-not $rt) { Fail 'neither docker nor podman is installed.' }
$deadline = (Get-Date).AddMinutes($WaitMinutes)
while ($true) {
  if (-not $Container) {
    foreach ($name in 'twin-postgres', 'twin-postgres-1') {
      if ((& $rt ps --filter "name=^$name$" --format '{{.Names}}') -eq $name) { $Container = $name; break }
    }
  }
  if ($Container) { & $rt exec $Container pg_isready -U postgres *> $null; if ($LASTEXITCODE -eq 0) { break } }
  if ((Get-Date) -ge $deadline) { break }
  Start-Sleep -Seconds 10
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
  & (Join-Path $PSScriptRoot 'prune-backups.ps1') -Folder $OutDir -Database $db -Keep $Keep
  if ($CopyTo) {
    try {
      # A network folder can be away, or go away halfway: the backup above stands, and only a whole copy gets its name.
      if (-not (Test-Path -LiteralPath $CopyTo -PathType Container)) { throw 'the folder cannot be reached.' }
      $partial = Join-Path $CopyTo "$db.partial"
      Copy-Item -LiteralPath $local -Destination $partial -Force -ErrorAction Stop
      Move-Item -LiteralPath $partial -Destination (Join-Path $CopyTo "$db-$stamp.dump") -ErrorAction Stop
      & (Join-Path $PSScriptRoot 'prune-backups.ps1') -Folder $CopyTo -Database $db -Keep $Keep
    } catch { Write-Host "error: the copy of $db to $CopyTo failed: $($_.Exception.Message)" -ForegroundColor Red; $failed = $true }
  }
}
if ($failed) { exit 1 }

# Status shows this and warns when it gets old. Fed through stdin: PowerShell 5.1 loses double quotes in arguments.
$at = (Get-Date).ToUniversalTime().ToString('o', [cultureinfo]::InvariantCulture)
$sql = "insert into ""AppSettings"" (""Key"", ""Value"") values ('last-backup', '$at') on conflict (""Key"") do update set ""Value"" = excluded.""Value"";"
$sql | & $rt exec -i $Container psql -q -U postgres -d twindb -v ON_ERROR_STOP=1
if ($LASTEXITCODE -ne 0) { Write-Host 'warning: the backup is good, but its time could not be saved for the Status page.' -ForegroundColor Yellow }
exit 0
