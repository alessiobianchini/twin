<#
.SYNOPSIS
  Starts Twin on this machine with Docker or Podman: one command from a clean clone (after scripts/init-env.ps1).
.DESCRIPTION
  Uses `compose up` when a compose provider exists. Without one (typical on Windows with Podman only) it starts the same
  services by hand: Postgres (pgvector) and the productivity MCP server in containers, and the Brain in a container
  (-Container) or natively with `dotnet run` (default). Natively, the Brain can reach services that listen on
  127.0.0.1 only, such as a default Ollama install, which a container cannot.
  The Telegram bot starts the same way as the Brain when TELEGRAM_BOT_TOKEN is set in .env.
  Settings come from .env (see .env.example). Nothing is published except 127.0.0.1:8080 (the UI) and, without compose,
  127.0.0.1:5432 / 127.0.0.1:8081 for the native Brain. Data lives in the volume `twin-postgres` and survives scripts/down.ps1.
.PARAMETER Container
  Run the Brain in a container too (without compose). It cannot reach an Ollama that listens on 127.0.0.1 only.
.PARAMETER Compose
  Force `compose up` and fail if no compose provider is installed.
.PARAMETER NoBuild
  Reuse the images already built.
#>
[CmdletBinding()]
param([switch]$Container, [switch]$Compose, [switch]$NoBuild)

# Continue, not Stop: in Windows PowerShell 5.1 a native command that writes to stderr (podman: 'looking up compose provider failed') would end the script. Exit codes are checked explicitly.
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$stateDir = Join-Path $root '.twin'

function Fail($message) { Write-Host "error: $message" -ForegroundColor Red; exit 1 }

# --- runtime: docker, else podman (started if its machine is stopped) ---
$rt = $null
foreach ($candidate in 'docker', 'podman') {
  if (Get-Command $candidate -ErrorAction SilentlyContinue) { $rt = $candidate; break }
}
if (-not $rt) { Fail 'neither docker nor podman is installed.' }
& $rt info *> $null
if ($LASTEXITCODE -ne 0) {
  if ($rt -eq 'podman') {
    Write-Host 'Starting the podman machine...'
    podman machine start | Out-Null
    & $rt info *> $null
  }
  if ($LASTEXITCODE -ne 0) { Fail "$rt is installed but not running." }
}

# --- .env ---
if (-not (Test-Path (Join-Path $root '.env'))) {
  & (Join-Path $PSScriptRoot 'init-env.ps1') -Directory $root
}
$envMap = @{}
Get-Content (Join-Path $root '.env') | ForEach-Object {
  if ($_ -match '^\s*([A-Za-z_][A-Za-z0-9_]*)=(.*)$') { $envMap[$Matches[1]] = $Matches[2] }
}
foreach ($required in 'TWIN_API_KEY', 'TOKEN_ENCRYPTION_KEY', 'POSTGRES_PASSWORD') {
  if ([string]::IsNullOrWhiteSpace($envMap[$required])) { Fail "$required is empty in .env (scripts/init-env.ps1 fills it)." }
}
function Setting($name, $default = '') { if ($envMap.ContainsKey($name) -and $envMap[$name] -ne '') { $envMap[$name] } else { $default } }

# Starts a native service under scripts/keep.ps1, which runs it again if it ends or hangs. The recorded process is the keeper.
function Start-Native($name, $project, $watch) {
  $keeper = Start-Process (Get-Process -Id $PID).Path -WorkingDirectory $root -WindowStyle Hidden -PassThru -ArgumentList `
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$(Join-Path $PSScriptRoot 'keep.ps1')`"", '-Name', $name, '-Project', $project, $watch
  Set-Content (Join-Path $stateDir "$name.pid") $keeper.Id
}

function Wait-Url($url, $seconds) {
  for ($i = 0; $i -lt $seconds; $i += 2) {
    try { if ((Invoke-WebRequest $url -UseBasicParsing -TimeoutSec 3).StatusCode -eq 200) { return $true } } catch { Start-Sleep 2 }
  }
  return $false
}

# --- compose path ---
& $rt compose version *> $null
$hasCompose = ($LASTEXITCODE -eq 0)
if ($Compose -and -not $hasCompose) { Fail "$rt has no compose provider." }
if ($hasCompose -and -not $Container) {
  $args = @('compose')
  if (Setting 'TELEGRAM_BOT_TOKEN') { $args += @('--profile', 'telegram') }
  if ((Setting 'TWIN_WEB_SEARCH') -eq 'true') { $args += @('--profile', 'web-search') }
  $args += @('up', '-d'); if (-not $NoBuild) { $args += '--build' }
  & $rt @args
  if ($LASTEXITCODE -ne 0) { Fail 'compose up failed.' }
  if (-not (Wait-Url 'http://127.0.0.1:8080/health' 120)) { Fail 'the Brain did not become healthy: run `compose logs brain`.' }
  Write-Host 'Twin is up: http://127.0.0.1:8080/  (sign in with TWIN_API_KEY from .env)'
  return
}

# --- by hand ---
function Exists($kind, $name) { & $rt $kind inspect $name *> $null; return ($LASTEXITCODE -eq 0) }
function Running($name) { return ((& $rt ps --filter "name=^$name$" --format '{{.Names}}') -eq $name) }

if (-not (Exists 'network' 'twin')) { & $rt network create twin | Out-Null }
if (-not (Exists 'volume' 'twin-postgres')) { & $rt volume create twin-postgres | Out-Null }

if (-not (Running 'twin-postgres')) {
  if (Exists 'container' 'twin-postgres') { & $rt rm -f twin-postgres | Out-Null }
  & $rt run -d --name twin-postgres --network twin --network-alias postgres --restart unless-stopped `
    -e "POSTGRES_PASSWORD=$(Setting 'POSTGRES_PASSWORD')" -v twin-postgres:/var/lib/postgresql/data `
    -p 127.0.0.1:5432:5432 pgvector/pgvector:pg17 | Out-Null
  if ($LASTEXITCODE -ne 0) { Fail 'could not start Postgres (is port 5432 free?).' }
}
for ($i = 0; $i -lt 30; $i++) {
  & $rt exec twin-postgres pg_isready -U postgres *> $null
  if ($LASTEXITCODE -eq 0) { break }
  Start-Sleep 2
}
if ($LASTEXITCODE -ne 0) { Fail 'Postgres did not become ready.' }

function Build-Image($tag, $project, $assembly, $withOcr = 'false', $withBrowser = 'false') {
  if ($NoBuild -and (Exists 'image' $tag)) { return }
  Write-Host "Building $tag..."
  & $rt build -t $tag --build-arg "PROJECT=$project" --build-arg "ASSEMBLY=$assembly" --build-arg "WITH_OCR=$withOcr" --build-arg "WITH_BROWSER=$withBrowser" $root | Out-Null
  if ($LASTEXITCODE -ne 0) { Fail "building $tag failed." }
}

Build-Image 'twin-productivity' 'src/Mcp/Twin.Mcp.Productivity/Twin.Mcp.Productivity.csproj' 'Twin.Mcp.Productivity'
if (Exists 'container' 'twin-productivity') { & $rt rm -f twin-productivity | Out-Null }
& $rt run -d --name twin-productivity --network twin --network-alias productivity --restart unless-stopped `
  -e "ConnectionStrings__productivitydb=Host=twin-postgres;Database=productivitydb;Username=postgres;Password=$(Setting 'POSTGRES_PASSWORD')" `
  -e "Productivity__ApiKey=$(Setting 'TWIN_API_KEY')" -e "Productivity__TokenEncryptionKey=$(Setting 'TOKEN_ENCRYPTION_KEY')" `
  -e "Productivity__Microsoft__ClientId=$(Setting 'MICROSOFT_CLIENT_ID')" -e "Productivity__Google__ClientId=$(Setting 'GOOGLE_CLIENT_ID')" `
  -e "Productivity__Google__ClientSecret=$(Setting 'GOOGLE_CLIENT_SECRET')" `
  -e "Productivity__Google__RedirectUri=$(Setting 'GOOGLE_REDIRECT_URI' 'http://localhost:8081/oauth/google/callback')" -p 127.0.0.1:8081:8080 twin-productivity | Out-Null
if ($LASTEXITCODE -ne 0) { Fail 'could not start the productivity server (is port 8081 free?).' }

# The search server keeps nothing: it is made again each time, so new settings are picked up.
if (Exists 'container' 'twin-searxng') { & $rt rm -f twin-searxng | Out-Null }
$webSearch = (Setting 'TWIN_WEB_SEARCH') -eq 'true'
if ($webSearch) {
  & $rt run -d --name twin-searxng --network twin --restart unless-stopped --security-opt no-new-privileges --cap-drop ALL `
    -e "SEARXNG_SECRET=$([guid]::NewGuid().ToString('N'))" -v "$(Join-Path $root 'searxng/settings.yml'):/etc/searxng/settings.yml:ro" `
    -p 127.0.0.1:8082:8080 docker.io/searxng/searxng:2026.12.29-66aa12c6f | Out-Null
  if ($LASTEXITCODE -ne 0) { Write-Host 'The search server did not start (is port 8082 free?): Twin works without web search.' -ForegroundColor Yellow }
}

# Brain settings shared by both modes. Names follow docker-compose.yml.
$brain = [ordered]@{
  'Twin__ApiKey'                       = Setting 'TWIN_API_KEY'
  'Twin__ServiceKey'                   = Setting 'TWIN_SERVICE_KEY'
  'Twin__Provider'                     = Setting 'TWIN_PROVIDER' 'Claude'
  'ANTHROPIC_API_KEY'                  = Setting 'ANTHROPIC_API_KEY'
  'Memory__EmbeddingEndpoint'          = Setting 'MEMORY_EMBEDDING_ENDPOINT'
  'Memory__EmbeddingModel'             = Setting 'MEMORY_EMBEDDING_MODEL' 'bge-m3'
  'Memory__EmbeddingApiKey'            = Setting 'INFERENCE_API_KEY'
  'Memory__QueryPrefix'                = Setting 'MEMORY_QUERY_PREFIX'
  'Memory__PassagePrefix'              = Setting 'MEMORY_PASSAGE_PREFIX'
  'Memory__ExtractFacts'               = Setting 'MEMORY_EXTRACT_FACTS' 'false'
  'Memory__ExtractionMode'             = Setting 'MEMORY_EXTRACTION_MODE' 'Review'
  'Browser__Path'                      = Setting 'TWIN_BROWSER_PATH'
  'Browser__NoSandbox'                 = Setting 'TWIN_BROWSER_NO_SANDBOX' $(if ($Container) { 'true' } else { 'false' })
  'Ocr__Path'                          = Setting 'TWIN_OCR_PATH'
  'Ocr__Languages'                     = Setting 'TWIN_OCR_LANGUAGES' 'eng'
  'WebSearch__Enabled'                 = if ($webSearch) { 'true' } else { 'false' }
  'WebSearch__Endpoint'                = if ($Container) { 'http://twin-searxng:8080' } else { 'http://127.0.0.1:8082' }
  'Twin__LocalModel__Provider'         = Setting 'LOCAL_MODEL_PROVIDER' 'None'
  'Twin__LocalModel__Endpoint'         = Setting 'LOCAL_MODEL_ENDPOINT' 'http://localhost/v1'
  'Twin__LocalModel__Model'            = Setting 'LOCAL_MODEL' 'none'
  'Twin__LocalModel__DisableThinking'  = Setting 'LOCAL_MODEL_DISABLE_THINKING' 'false'
}

if ($Container) {
  Build-Image 'twin-brain' 'src/Twin.Brain/Twin.Brain.csproj' 'Twin.Brain' (Setting 'TWIN_WITH_OCR' 'false') (Setting 'TWIN_WITH_BROWSER' 'false')
  if (Exists 'container' 'twin-brain') { & $rt rm -f twin-brain | Out-Null }
  $runArgs = @('run', '-d', '--name', 'twin-brain', '--network', 'twin', '--restart', 'unless-stopped', '-p', '127.0.0.1:8080:8080',
    '-e', "ConnectionStrings__twindb=Host=twin-postgres;Database=twindb;Username=postgres;Password=$(Setting 'POSTGRES_PASSWORD')",
    '-e', 'Mcp__Servers__productivity=http://twin-productivity:8080/mcp')
  foreach ($k in $brain.Keys) { $runArgs += @('-e', "$k=$($brain[$k])") }
  & $rt @runArgs 'twin-brain' | Out-Null
  if ($LASTEXITCODE -ne 0) { Fail 'could not start the Brain container (is port 8080 free?).' }
} else {
  New-Item -ItemType Directory -Force $stateDir | Out-Null
  $pidFile = Join-Path $stateDir 'brain.pid'
  # After a reboot the recorded number can belong to any other program: look at what is running, not only at the number.
  $running = if (Test-Path $pidFile) { Get-CimInstance Win32_Process -Filter "ProcessId=$([int](Get-Content $pidFile))" -ErrorAction SilentlyContinue }
  $running = $running -and $running.CommandLine -match 'Twin\.Brain'
  if ($running -and -not (Wait-Url 'http://127.0.0.1:8080/health' 10)) {
    Write-Host 'The native Brain is running but does not answer: starting it again.'
    & (Join-Path $PSScriptRoot 'down.ps1') -BrainOnly
    $running = $false
  }
  if ($running) {
    Write-Host 'The native Brain is already running: restart it with scripts/down.ps1 then up.ps1 to apply new settings.'
  } else {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Fail 'the .NET SDK is needed to run the Brain natively (or use -Container).' }
    $env:ASPNETCORE_URLS = 'http://127.0.0.1:8080'
    # Voice: programs on this machine, so only for the native Brain.
    $brain['Voice__WhisperPath'] = Setting 'TWIN_VOICE_WHISPER'
    $brain['Voice__ModelPath'] = Setting 'TWIN_VOICE_MODEL'
    $brain['Voice__FfmpegPath'] = Setting 'TWIN_VOICE_FFMPEG' 'ffmpeg'
    $brain['Voice__Language'] = Setting 'TWIN_VOICE_LANGUAGE'
    $env:ConnectionStrings__twindb = "Host=127.0.0.1;Port=5432;Database=twindb;Username=postgres;Password=$(Setting 'POSTGRES_PASSWORD')"
    $env:Mcp__Servers__productivity = 'http://127.0.0.1:8081/mcp'
    foreach ($k in $brain.Keys) { Set-Item -Path "Env:$k" -Value $brain[$k] }
    Start-Native 'brain' 'src/Twin.Brain' '-HealthUrl http://127.0.0.1:8080/health'
  }
}

if (-not (Wait-Url 'http://127.0.0.1:8080/health' 180)) { Fail 'the Brain did not become healthy: see .twin/brain.err (native) or `logs twin-brain`.' }

# The bot keeps no state: it is always restarted, so a new token or chat id is picked up.
& (Join-Path $PSScriptRoot 'down.ps1') -TelegramOnly
if (Setting 'TELEGRAM_BOT_TOKEN') {
  $telegram = [ordered]@{
    'Telegram__BotToken'       = Setting 'TELEGRAM_BOT_TOKEN'
    'Telegram__AllowedChatIds' = Setting 'TELEGRAM_ALLOWED_CHAT_IDS'
    'Telegram__Language'       = Setting 'TELEGRAM_LANGUAGE' 'en'
    'Telegram__BrainApiKey'    = Setting 'TWIN_SERVICE_KEY' (Setting 'TWIN_API_KEY')
  }
  if ($Container) {
    Build-Image 'twin-telegram' 'src/Channels/Twin.Telegram/Twin.Telegram.csproj' 'Twin.Telegram'
    $runArgs = @('run', '-d', '--name', 'twin-telegram', '--network', 'twin', '--restart', 'unless-stopped', '-e', 'services__brain__http__0=http://twin-brain:8080')
    foreach ($k in $telegram.Keys) { $runArgs += @('-e', "$k=$($telegram[$k])") }
    & $rt @runArgs 'twin-telegram' | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail 'could not start the Telegram bot container.' }
  } else {
    New-Item -ItemType Directory -Force $stateDir | Out-Null
    $env:services__brain__http__0 = 'http://127.0.0.1:8080'
    foreach ($k in $telegram.Keys) { Set-Item -Path "Env:$k" -Value $telegram[$k] }
    $env:Telegram__HeartbeatFile = Join-Path $stateDir 'telegram.heartbeat'
    Start-Native 'telegram' 'src/Channels/Twin.Telegram' "-HeartbeatFile `"$($env:Telegram__HeartbeatFile)`""
  }
  Write-Host 'The Telegram bot is starting: its log is .twin/telegram.log (native) or `logs twin-telegram`.'
  if (-not (Setting 'TELEGRAM_ALLOWED_CHAT_IDS')) {
    Write-Host 'TELEGRAM_ALLOWED_CHAT_IDS is empty: send the bot a message, copy the chat id from its log into .env and run this script again.'
  }
}
Write-Host 'Twin is up: http://127.0.0.1:8080/  (sign in with TWIN_API_KEY from .env)'
Write-Host 'Stop it with scripts/down.ps1 (your data stays in the volume twin-postgres).'
