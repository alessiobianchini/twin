<#
.SYNOPSIS
  Deletes the dumps of one database that are no longer worth keeping. Called by scripts/backup.ps1.
.DESCRIPTION
  Keeps the newest -Keep dumps, the last one of each of the newest -Days days and the last one of each of the newest -Weeks
  weeks, so many backups in one day do not push out the older days. Only files named <database>-yyyyMMdd-HHmmss.dump are looked at.
.PARAMETER Keep
  How many of the newest to keep whatever their day (default 14). 0 deletes nothing.
#>
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Folder, [Parameter(Mandatory = $true)][string]$Database, [int]$Keep = 14, [int]$Days = 14, [int]$Weeks = 8)

$ErrorActionPreference = 'Stop'
if ($Keep -le 0) { return }

$pattern = '^' + [regex]::Escape($Database) + '-(?<day>\d{8})-\d{6}\.dump$'
$files = @(Get-ChildItem -LiteralPath $Folder -File | Where-Object { $_.Name -match $pattern } | Sort-Object Name -Descending)
$seenDays = @{}
$seenWeeks = @{}
for ($i = 0; $i -lt $files.Count; $i++) {
  $null = $files[$i].Name -match $pattern
  $day = [datetime]::ParseExact($Matches['day'], 'yyyyMMdd', [cultureinfo]::InvariantCulture)
  $monday = $day.AddDays(-(([int]$day.DayOfWeek + 6) % 7))
  $wanted = $i -lt $Keep
  # Newest first: the first dump met of a day or of a week is its last one.
  if (-not $seenDays.ContainsKey($day)) { $seenDays[$day] = $true; if ($seenDays.Count -le $Days) { $wanted = $true } }
  if (-not $seenWeeks.ContainsKey($monday)) { $seenWeeks[$monday] = $true; if ($seenWeeks.Count -le $Weeks) { $wanted = $true } }
  if (-not $wanted) { Remove-Item -LiteralPath $files[$i].FullName -Force }
}
