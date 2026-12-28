<#
Removes the local branches whose pull request was merged (the branch is gone on GitHub, which deletes it on merge).
Only branches that are fully merged into main or whose remote branch was deleted are removed; main and the current branch stay.
Usage: powershell -File scripts/clean-branches.ps1
#>
$ErrorActionPreference = 'Stop'
git fetch --prune --quiet
$current = (git branch --show-current).Trim()
$gone = git for-each-ref --format='%(refname:short) %(upstream:track)' refs/heads |
    Where-Object { $_ -match '\[gone\]' } | ForEach-Object { ($_ -split ' ')[0] }
$merged = git branch --merged main --format='%(refname:short)'
$targets = @($gone) + @($merged) | Where-Object { $_ -and $_ -ne 'main' -and $_ -ne $current } | Sort-Object -Unique
foreach ($b in $targets) {
    git branch -D $b | Out-Null
    Write-Host "Removed $b"
}
if (-not $targets) { Write-Host 'Nothing to remove.' }
