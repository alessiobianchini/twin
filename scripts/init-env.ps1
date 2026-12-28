<#
.SYNOPSIS
  Creates .env from .env.example with fresh random secrets, so the first start only needs your Claude key.
.DESCRIPTION
  Never overwrites an existing .env. Fills TWIN_API_KEY, TOKEN_ENCRYPTION_KEY and POSTGRES_PASSWORD with random
  values and leaves ANTHROPIC_API_KEY empty: add it by hand (or leave it and use `ant auth login` outside Docker).
  The secrets are written to .env only; nothing is printed.
#>
[CmdletBinding()]
param([string]$Directory)

# Not a parameter default: $PSScriptRoot is empty when the script text is run rather than the file (some hosts do that).
if (-not $Directory) {
  $here = if ($PSCommandPath) { Split-Path -Parent $PSCommandPath } elseif ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
  $Directory = Split-Path -Parent $here
}

$example = Join-Path $Directory '.env.example'
$target = Join-Path $Directory '.env'
if (-not (Test-Path $example)) { throw ".env.example not found in $Directory" }
if (Test-Path $target) { Write-Host ".env already exists: left untouched."; return }

function New-Secret([int]$Bytes) {
  # Create().GetBytes works on Windows PowerShell 5.1 and PowerShell 7 (RandomNumberGenerator.Fill is .NET Core only).
  $buffer = New-Object byte[] $Bytes
  $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
  try { $rng.GetBytes($buffer) } finally { $rng.Dispose() }
  if (-not ($buffer | Where-Object { $_ -ne 0 })) { throw 'The random generator returned only zeros: no secret was written.' }
  [Convert]::ToBase64String($buffer)
}

$values = @{
  TWIN_API_KEY         = New-Secret 32
  TWIN_SERVICE_KEY     = New-Secret 32
  TOKEN_ENCRYPTION_KEY = New-Secret 32
  POSTGRES_PASSWORD    = (New-Secret 24).Replace('+', 'A').Replace('/', 'B').Replace('=', 'C')
}

$lines = Get-Content $example | ForEach-Object {
  if ($_ -match '^(?<name>[A-Z_]+)=$' -and $values.ContainsKey($Matches['name'])) { "$($Matches['name'])=$($values[$Matches['name']])" } else { $_ }
}
# LF line endings: the file is read by Linux containers.
[System.IO.File]::WriteAllText($target, (($lines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))
Write-Host ".env created. Next: put your ANTHROPIC_API_KEY in it, then run: docker compose up -d --build"
Write-Host "Open http://127.0.0.1:8080/ and enter TWIN_API_KEY from .env."
