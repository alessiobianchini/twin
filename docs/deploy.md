# Deploying Twin

Twin runs as a few containers: Postgres (with pgvector), the Brain, the Productivity MCP server, and optionally the
Telegram channel and a local-model service. `docker-compose.yml` describes all of it. CI builds the images and starts
Postgres, Brain and Productivity on every change, so the recipe is tested, but **not with real Claude credentials,
Telegram or Microsoft/Google accounts** (Telegram and Google were tried by hand on an install made with `scripts/up.ps1`): do a first run by hand after you deploy.

## First start

```bash
cp .env.example .env        # then fill it in: the empty values are required
# Windows: powershell -File scripts/init-env.ps1   (creates .env with random secrets; add ANTHROPIC_API_KEY by hand)
docker compose up -d --build
docker compose ps           # brain, productivity and postgres should become "healthy"
```

### Windows: one command

```powershell
powershell -File scripts/init-env.ps1     # once: creates .env with random secrets
powershell -File scripts/up.ps1           # starts Postgres, the productivity server and the Brain, then prints the URL
powershell -File scripts/down.ps1         # stops them; your data stays in the volume twin-postgres (-RemoveData deletes it)
```

`up.ps1` works with Docker or Podman (it starts the Podman machine if needed). With a compose provider it runs `compose up`;
without one (Podman alone on Windows has none) it starts the same services by hand, and runs the Brain natively with
`dotnet run` so that it can reach an Ollama that listens on `127.0.0.1` only (a container cannot; `-Container` runs it in a
container anyway). Settings come from `.env`: for example `MEMORY_EMBEDDING_ENDPOINT=http://127.0.0.1:11434/v1` and
`MEMORY_EMBEDDING_MODEL=bge-m3` for Ollama embeddings, or the `LOCAL_MODEL_*` values below. After a change in `.env`, run
`down.ps1` and `up.ps1` again. The native Brain writes its log to `.twin/brain.log` and `.twin/brain.err`.

Podman works too (`podman compose`). Add the optional services with profiles:

```bash
docker compose --profile telegram up -d            # needs TELEGRAM_BOT_TOKEN and TELEGRAM_ALLOWED_CHAT_IDS
docker compose --profile web-search up -d          # needs TWIN_WEB_SEARCH=true (see docs/reference.md)
docker compose --profile local-models up -d        # needs ONNX models in ./models (see docs/reference.md)
```

Generate secrets with `openssl rand -base64 32` (PowerShell: `[Convert]::ToBase64String((1..32 | % { Get-Random -Maximum 256 }))`).
Every key must have at least 24 characters or the service refuses to start.

## What is exposed

- The Brain listens on `127.0.0.1:8080` only. For remote use put a reverse proxy with TLS in front of it, or use
  Tailscale. Do not publish it to the internet as it is: the only protection is the shared key.
- Postgres, Productivity and Inference are reachable only inside the compose network.
- `/alive` and `/health` answer without a key (status only).

## Checking it works

Open `http://127.0.0.1:8080/` for the desktop UI and enter `TWIN_API_KEY`; the Status page shows what is configured. From a shell:

```bash
curl -s http://127.0.0.1:8080/health                                              # Healthy
curl -s -o /dev/null -w '%{http_code}\n' -X POST http://127.0.0.1:8080/api/chat   # 401 without the key
curl -s -X POST http://127.0.0.1:8080/api/chat -H "X-Twin-Key: $TWIN_API_KEY" -H 'Content-Type: application/json' \
     -d '{"message":"What time is it?","channel":"cli"}'
```

The last call uses the Claude API and needs a valid `ANTHROPIC_API_KEY` (or a credit balance) in `.env`.

## Without a Claude key: a local model

Set `TWIN_PROVIDER=Local` and the three `LOCAL_MODEL_*` values in `.env` (provider `OpenAICompatible`, the endpoint ending in `/v1`, the model name from `GET <endpoint>/models`) and leave `ANTHROPIC_API_KEY` empty. The local model then runs every turn, tools and confirmations included, and nothing leaves your network. The server must support tool calling (vLLM: `--enable-auto-tool-choice` with the right `--tool-call-parser`). A small model may call tools worse than Claude: the confirmation of risky actions works the same.

Reasoning models (Qwen3 and similar) can spend a minute thinking before a tool call. Set `LOCAL_MODEL_DISABLE_THINKING=true` to send `chat_template_kwargs: {enable_thinking: false}` with every request: on the reference vLLM a turn with a tool call and a confirmation went from about a minute to about 7 seconds, at the price of less deliberate answers. `Twin:LocalModel:TurnTimeoutSeconds` (default 180) bounds one turn; past it the user gets a clear message.

## Backup and restore

Everything Twin knows is in the Postgres volume (`twin-postgres`): conversations, memory facts, the audit log and the
encrypted OAuth tokens. Facts are stored **unencrypted**, so protect the backups like the database.

On Windows, with Docker or Podman, the scripts do it for you:

```powershell
powershell -File scripts/backup.ps1                         # dated dumps of twindb and productivitydb in backups/
powershell -File scripts/restore.ps1 -File backups\twindb-20261222-000650.dump -Database twindb_check   # try a restore on a copy first
powershell -File scripts/restore.ps1 -File backups\twindb-20261222-000650.dump                          # restore over the live database (stop the Brain first)
```

`backup.ps1` lists each dump back before it counts it as a backup. It keeps the newest 14, the last one of each of the newest
14 days and the last one of each of the newest 8 weeks. API keys are not in the database, so they are not in the dumps.

Have it done every day, with a copy in a second folder (an encrypted disk, better not the same one):

```powershell
powershell -File scripts/backup.ps1 -DailyAt 13:00 -CopyTo E:\twin-backups
```

This registers the Windows task `Twin backup`; if the PC is off at that time, the backup is made when you are signed in again.
Status shows when the last good backup was made and, after two days without one, reports a problem, which the Telegram bot sends too.
When the second folder cannot be reached, for example a NAS that is off, the backup is still made in `backups/`, but it does not count as good.
A backup made without the script is not seen there.

Elsewhere, with compose: `docker compose exec -T postgres pg_dump -U postgres -Fc twindb > twindb.dump` and
`pg_restore --clean --if-exists --no-owner -d twindb` inside the container.

Keep `TOKEN_ENCRYPTION_KEY` with the backup (not in the same place as the dumps): without it the linked Microsoft/Google
accounts cannot be read again. An automated test dumps and restores a database in CI and compares facts, vectors, persona and migrations.

The running version is shown in Status (and as `version` in `GET /api/status`): the release tag in an image, `0.0.0-dev` for an image built by hand (`1.0.0` when run from source).

## Updating

From a clone (builds the images here):

```bash
git pull
docker compose up -d --build
```

From published images (`TWIN_VERSION` in `.env`, for example `0.2.0`; `TWIN_REGISTRY` defaults to `ghcr.io/alessiobianchini`):

```bash
docker compose pull
docker compose up -d
```

The Brain applies its migrations on start, and **migrations only go forward**. Before every update:

1. Take a backup (`scripts/backup.ps1`, see above) and read the release notes for the version.
2. Update, then check Status: every dependency should be green.

To roll back, set `TWIN_VERSION` to the previous version **and restore the backup taken before the update**: an older Brain cannot read a database that a newer one has migrated. Run one Brain instance only: turns are serialised in memory, not across instances.

## Housekeeping: branches

GitHub deletes a pull request's branch when it is merged (repository setting "Automatically delete head branches"), and `git fetch` prunes the deleted ones (`git config fetch.prune true`). To remove the local branches that are left, run `scripts/clean-branches.ps1`: it deletes branches merged into `main` or gone from GitHub, never `main` or the one you are on.

## Releasing

Tag a commit on `main` and push the tag:

```bash
git tag v0.2.0 && git push origin v0.2.0
```

`.github/workflows/release.yml` builds the Brain, Productivity, Telegram and Inference images, pushes them to GHCR as `0.2.0`, `0.2` and `latest` (a tag with a suffix such as `v0.2.0-rc.1` is a pre-release: only its own tag, never `latest`) and creates a GitHub release whose notes list the merged pull requests. Write the upgrade note (new migrations, new settings) in the release body when a version needs one.

## Wrong keys are throttled

Ten wrong keys from one address within a minute lock that address out of `/api` for 1 minute (HTTP 429 with `Retry-After`), then 2, 4, 8 and at most 15 minutes while it keeps failing, even with the right key. The lock is logged by address only; the key tried is never logged. The state is in memory (a restart clears it) and keyed by the connecting address: behind a reverse proxy every client shares the proxy's address unless forwarded headers are configured, so prefer Tailscale or keep the proxy's own rate limit in front.

## Rotating the shared key

Change `TWIN_API_KEY` in `.env` and run `docker compose up -d`: Brain, Productivity and Telegram pick it up together.

To rotate without a moment where clients are refused, keep the old key valid while you move them: set `Twin__PreviousApiKey` to the old value, set the new `TWIN_API_KEY`, restart, update the clients (Telegram, scripts), then remove `Twin__PreviousApiKey` and restart again. Browsers are not affected: they hold a device token (below), not the key.

## Devices

Signing in to the desktop UI swaps the key for a token of that browser (`tws_…`). Only a hash of it is stored, so the key does not stay on the device and a leaked database cannot sign anyone in. Status > Devices lists every browser that is signed in; Revoke signs one out at once, and Sign out in the app revokes the current one. A token cannot create other tokens: only the key can. Telegram and scripts send a key of their own, see below.

## Service key

Set `TWIN_SERVICE_KEY` (at least 24 characters, different from `TWIN_API_KEY`; `scripts/init-env.ps1` creates one) and the Telegram bot uses it instead of the key you type in the browser. It opens `/api` like a device token does and cannot create sessions, so a leaked bot configuration cannot sign in new browsers. Scripts and the CLI can send it in `X-Twin-Key` too. Empty: they keep using `TWIN_API_KEY`. Rotate it on its own: change `TWIN_SERVICE_KEY` in `.env`, then `docker compose up -d`.
The local-model service uses `INFERENCE_API_KEY` when set. Rotating `TOKEN_ENCRYPTION_KEY` unlinks every account.

## Logs

`docker compose logs -f brain`. Without compose, the native Brain and bot write to `.twin/brain.log` and `.twin/telegram.log`; the log of the run before is kept as `*.previous.log`. If one of them ends, or gives no sign of life for about two minutes, `scripts/keep.ps1` starts it again and notes it in `.twin/*.restarts.log`.

Routine database commands and HTTP calls are not logged; failures are. To see them while you look for a problem, set `Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command` or `Logging__LogLevel__System.Net.Http.HttpClient` to `Information` in the environment of the service. Set `OTEL_EXPORTER_OTLP_ENDPOINT` to send traces and metrics to a collector.

## Remote access with Tailscale

Reach Twin from your phone or another computer without opening anything to the internet. Install Tailscale on the machine that runs Twin and on the device you connect from, sign both in to the same tailnet, then on the Twin machine:

```
tailscale serve --bg 8080
tailscale serve status
```

`serve` publishes `http://127.0.0.1:8080` as `https://<machine>.<tailnet>.ts.net` for devices of your tailnet only, with a certificate Tailscale manages. Open that address, sign in with the key, and the browser can install the desktop UI (the service worker needs HTTPS). **Do not use `tailscale funnel`**: it publishes to the whole internet, where the shared key would be the only protection.

Notes from reading the code, not from a tested setup (this guide has not been run end to end yet):

- Behind `serve` every request reaches the Brain from `127.0.0.1`, so the wrong-key lock-out (see above) is shared by all your devices: ten wrong keys from one of them lock all of them out for a minute.
- The desktop UI keeps a token per browser. Sign a device out from the Devices panel when you lose it; its token stops working at once.
- The Telegram bot talks to the Brain inside the compose network and needs none of this.

## Production checklist

Before relying on Twin for real data:

- [ ] `TWIN_API_KEY`, `TWIN_SERVICE_KEY` and `POSTGRES_PASSWORD` are random, at least 24 characters, and only in `.env` (which is not in git).
- [ ] Only `127.0.0.1:8080` is published; remote access goes through Tailscale `serve` or a TLS reverse proxy, never plain HTTP and never `funnel`.
- [ ] A backup exists and the restore was tried: `scripts/backup.ps1`, then `scripts/restore.ps1` into a scratch database.
- [ ] Status shows every line green (model, embeddings, Postgres, tools) and, if you use the Telegram bot, you have seen it send a health alert (stop the embedding service for two minutes and start it again).
- [ ] `TELEGRAM_ALLOWED_CHAT_IDS` lists only your own chats.
- [ ] You know where the data is: Postgres volume `twin-postgres`, unencrypted; disk encryption on the machine is your call.
- [ ] Upgrades are pulled by tag (`TWIN_VERSION`), not `latest`, so a restart does not change the version under you.

## Known limits

- One Brain instance, one user.
- Wrong keys are throttled per address (see above), but the keys and the network boundary are still the protection: do not expose the API on plain HTTP.
- Local models are CPU-bound on most machines (a 3B model answers at a few tokens per second).
- Not tested end to end with a Claude API key, a Microsoft account or a real ONNX model. Every Google tool has been run with a real account; Telegram has had a first real use only.
