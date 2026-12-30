# Troubleshooting

Start with **Status**: each dependency (database, tools, embeddings, model) shows green or red with the reason and its latency. After 3 chat turns in a row that failed because the model did not answer, a red "recent chat turns" line appears there too; one good turn clears it.
The log of the Brain has one line per problem; a failed request shows a *Reference* id you can find in it. No message text or key is logged.

## Messages in the app

| You see | It means | Do |
|---|---|---|
| "Invalid key." | The access key is wrong. | Use `TWIN_API_KEY` from `.env`. |
| "Too many wrong keys. Try again in N seconds." | Ten wrong keys in a minute lock your address for 1-15 minutes. | Wait; the right key does not unlock it earlier. A restart clears it. |
| Status says "telegram bot: not heard from" | The bot stopped or cannot reach the Brain. | It is started again by itself; if not, see `.twin/telegram.previous.log` and run `scripts/up.ps1`. |
| "The Brain is not responding: ..." | The page cannot reach the Brain. | Check it runs (`http://127.0.0.1:8080/health`); `scripts/up.ps1`. |
| "The model is unreachable. Check Status..." | The chat model did not connect or errored. | Status > local model / Claude credentials. Start vLLM/Ollama, check `LOCAL_MODEL_ENDPOINT`, or set `ANTHROPIC_API_KEY` / `ant auth login`. |
| "The model did not answer in time..." | The model is loaded or overloaded. | Try again; for a local model raise `Twin:LocalModel:TurnTimeoutSeconds`. |
| "The turn failed. Try again." | A failure that is not the model's. | Look for the Reference id in the Brain log. |
| "Error 4xx/5xx" with a Reference | The server refused or failed. | 400: read the text, it names the field. 403 on sessions: only the master key can sign browsers in. 5xx: the log. |
| Reply starts with "[Reply from the local model, without tools]" | Claude was unreachable; the local model answered without tools. | Fix Claude credentials, or use `Twin:Provider=Local`. |
| "Documents need the embedding service..." / "...not available: try again later." | Adding a document needs embeddings. | See *Embeddings* below. |
| "There is no persona to test yet" / "The twin test needs a local model" | The Twin test needs persona lines and a local model. | Add Voice lines; configure the local model. |
| Import "Failed" | The local model could not read the text or is down. | Status > local model; try a smaller text. |

## Embeddings (memory recall is silent)

Status shows "degraded: the embedding service does not answer (recall is paused)". Facts are still saved; their vectors are computed within ten minutes of the service returning. Check `Memory:EmbeddingEndpoint` and that the model is loaded (Ollama unloads idle models; the Brain keeps it warm every `Memory:KeepWarmMinutes`).
Changing the embedding model is safe: vectors of different models or lengths are never compared, and the maintenance job recomputes the old ones in the background. Until then recall finds only facts embedded by the current model.

## The Brain does not start

- "key shorter than 24 characters": run `scripts/init-env.ps1` or set a longer `TWIN_API_KEY` / `TWIN_SERVICE_KEY` (the two must differ).
- "Memory:ExtractFacts needs a local model": set `LOCAL_MODEL_PROVIDER`, `LOCAL_MODEL_ENDPOINT`, `LOCAL_MODEL`, or turn extraction off.
- Embeddings endpoint "not on this machine": point it to localhost or set `Memory:AllowRemoteEmbeddings` knowingly.
- A migration fails at start: take a copy of the volume, read the first error in the log. Never edit applied migrations. An older Brain cannot read a database a newer one migrated: restore the backup from before the update (see [deploy.md](deploy.md), Updating).

## Telegram does not answer

The chat id must be in `Telegram:AllowedChatIds` (the log names the id of an ignored chat). Check the token, and that the Brain answers the bot's service key (`TWIN_SERVICE_KEY`).

## Data

Backups and restore: [deploy.md](deploy.md), *Backup and restore*. Keep `TOKEN_ENCRYPTION_KEY` with the backup, in another place: without it linked mail accounts cannot be read.
