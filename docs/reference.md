# Reference

Every feature, setting and API route in one place. New here? Start with the [README](../README.md); to use Twin day to day read the
[user guide](user-guide.md); to put it on a server read [deploy](deploy.md).

**Contents:** [Run from source](#run-from-source) · [Telegram](#telegram) · [Email, calendar and tasks](#email-calendar-and-tasks) · [Local models](#local-models-twininference) · [Memory](#memory) · [Voice messages](#voice-messages) · [Web search](#web-search) · [Documents](#documents) · [Past conversations](#past-conversations) · [Desktop UI](#desktop-ui) · [Persona](#persona-alter-ego) · [Imports](#import-a-whatsapp-chat) · [Reminders](#reminders) · [Autonomy](#what-twin-may-do-on-its-own) · [Review queue](#review-queue-memory-candidates) · [API](#api) · [Tests and migrations](#tests-and-migrations)

## Run from source

Needs the .NET 11 SDK, a container runtime for Postgres (Docker, or Podman with `ASPIRE_CONTAINER_RUNTIME=podman`) and Claude credentials: `ant auth login` on a developer machine, or `ANTHROPIC_API_KEY`.

```powershell
dotnet user-secrets set "Parameters:twin-api-key" "<long random value>" --project src/Twin.AppHost
dotnet run --project src/Twin.AppHost
```

Every service refuses to start with a key shorter than 24 characters. Generate one with `[Convert]::ToBase64String((1..32 | ForEach-Object { Get-Random -Maximum 256 }))` in PowerShell or `openssl rand -base64 32`.
A chat message is limited to 20,000 characters and one picture of 3 MB (HTTP 400 above it). Every service answers `/alive` and `/health` in any environment (status only, no details): do not expose them to the internet.

Then, in another terminal:

```powershell
$env:TWIN_API_KEY = "<same value>"
$env:TWIN_URL = "https://localhost:7083"   # the Brain's https endpoint shown in the Aspire dashboard
dotnet run --project src/Channels/Twin.Cli -- "what time is it?"
```

Sending an email and creating or moving an event always ask for confirmation first; the CLI shows what will be done and waits for your answer.

## Telegram

1. Create a bot with @BotFather and copy its token.
2. Set the AppHost parameters:

   ```powershell
   dotnet user-secrets set "Parameters:telegram-bot-token" "<token>" --project src/Twin.AppHost
   dotnet user-secrets set "Parameters:telegram-allowed-chat-ids" "" --project src/Twin.AppHost
   ```

3. Run the AppHost and send any message to the bot: it is ignored, and the log of the `telegram` resource shows your chat id.
4. Put that id in `telegram-allowed-chat-ids` (comma-separated for more chats) and restart.

With `scripts/up.ps1` or compose, put the token and the chat ids in `.env` instead (`TELEGRAM_BOT_TOKEN`, `TELEGRAM_ALLOWED_CHAT_IDS`) and run the script again after each change.

**Streaming.** The reply appears in Telegram as it is written, with a local model and with Claude: a message is edited at most every 1.5 seconds, then replaced by the final one (with the confirm buttons, if any). Claude streaming is tested against a stub server that replays the documented stream format, not yet against a real API key. **Documents.** Send the bot a `.md` or `.txt` file (up to 1 MB) or a `.docx` or `.pdf` file (up to 10 MB; a scanned PDF needs [OCR](#documents)) and it is saved as a document you can ask about. **Pictures.** Send a photo, or a JPEG, PNG or WebP file (up to 3 MB), with or without a caption, and Twin answers about it. Anything else is refused with a short message. Commands: `/new` (`/nuova`) starts a new conversation, `/brief` sends the morning brief now, `/reminders` (`/promemoria`) lists the next reminders with a ❌ button to cancel each, `/documents` (`/documenti`) lists your documents with a 🗑 button to delete each, `/status` (`/stato`) shows what works and what does not, `/language en|it|es|fr|de` (`/lingua`) switches the language of the bot and of the desktop app. Dangerous actions arrive with ✅ Confirm / ❌ Cancel buttons. The current conversation of each chat is stored by the Brain, so a restart of the bot keeps it; `/new` starts a new one.

### Morning brief

At 07:30 on weekdays (Europe/Rome) the Telegram channel asks Twin for the day's brief (agenda, unread email that needs action, tasks due, reminders of the day) and sends it to every allowed chat.
The brief opens a new conversation, so you can reply to it directly. Twin only proposes actions in the brief; sending or creating still goes through the usual confirmation.

Settings of the `telegram` project (Quartz cron format, seconds first):

| Key | Default |
|---|---|
| `Telegram:Language` | `en` (or `it`, `es`, `fr`, `de`: the bot's fixed messages and the morning brief request) |
| `Telegram:MorningBrief:Enabled` | `true` |
| `Telegram:MorningBrief:Cron` | `0 30 7 ? * MON-FRI` |
| `Telegram:MorningBrief:TimeZone` | `Europe/Rome` |
| `Telegram:MorningBrief:CatchUpHours` | `4` (how late the brief may be; `0`: only at its time) |

If Twin is off at 07:30 or the model does not answer, the brief is sent as soon as it can be, up to four hours late (a new try every ten minutes; a failed try leaves no conversation behind), and never twice: one you asked for with `/brief` after 07:30 counts. If the four hours pass without one, the bot says so once. The commands `/new` and `/memories` also answer to `/nuova` and `/ricordi`, in any language.

**Daily digest.** After the morning brief the bot sends one more message with what Twin did on its own in the last 24 hours (writes that ran without asking, up to 8 lines), and nothing when there was nothing. The same list, with how to undo each, is in Status.

**Health alerts.** Every minute the bot reads the Brain's Status. When a part (the model, embeddings, a tool server, repeated failed chat turns) fails two checks in a row it writes to the allowed chats once, and again when it works. One failed check says nothing. If the Brain cannot be reached for two checks in a row, that is reported too (as "brain"); the bot reaches Telegram on its own.

**Language.** The language picker in the desktop UI is stored in the Brain (`GET/PUT /api/settings/language`: `en`, `it`, `es`, `fr` or `de`) and the bot follows it within 30 seconds; `Telegram:Language` is only the default until someone chooses. A browser that never chose a language adopts the stored one after sign-in. The chosen language is also told to the model as a default for its replies (a short message like "ok" no longer flips the answer to English); a message written in another language is still answered in that language.

## Email, calendar and tasks

The Productivity MCP server works with any number of Microsoft accounts (Outlook.com, Microsoft 365) and Google accounts (Gmail, Calendar, Tasks), plus calendar and reminder accounts over CalDAV (iCloud and any standard CalDAV server).
Each provider is optional: configure only the ones you use. Microsoft and Google need the token encryption key:

```powershell
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
dotnet user-secrets set "Parameters:token-encryption-key" ([Convert]::ToBase64String($bytes)) --project src/Twin.AppHost
```

Tools: `list_accounts`, `connect_microsoft_account`, `connect_google_account`, `list_events`, `create_event`, `move_event` and `cancel_event` (all need confirmation), `list_emails`, `search_emails` (words, sender, dates; received mail only, and for Microsoft only the inbox), `read_email` (lists the attachments too), `send_email` and `reply_email` (both need confirmation; a reply stays in its conversation and goes to the sender only), `draft_reply` and `create_draft` (they send nothing), `list_tasks`, `create_task`, `complete_task` and `update_task` (title and due date; both need confirmation). `list_sent_emails` also exists, but only the Brain's mail import calls it: it is not offered to the model (see [Import from sent mail](#import-from-sent-mail)). The same holds for `get_email_attachment`: the Brain's own tool `read_attachment` calls it, up to 10 MB, and gives the model the text of a PDF, Word, `.txt` or `.md` file in parts of 12,000 characters. The file is not kept, and its text counts as external content.
`create_event`, `move_event` and `cancel_event` invite nobody, and all-day events and events with other people are not moved. Events with other people are not deleted either.
An account linked before these tools existed for its suite was not asked for the permission to write: link it again with the same name and address. For Microsoft, add the new permissions to the app registration first. The Microsoft writing tools are tested with a fake server only, not yet with a real account.
Tokens are stored in Postgres encrypted with AES-256-GCM; changing `token-encryption-key` means linking the accounts again.

### Microsoft accounts

1. In the Entra admin center, register an app:
   - Supported account types: **any organizational directory and personal Microsoft accounts**.
   - Authentication → **Allow public client flows: Yes** (device code login).
   - API permissions (Microsoft Graph, delegated): `User.Read`, `Mail.ReadWrite` (drafts), `Mail.Send`, `Calendars.ReadWrite`, `Tasks.ReadWrite`, `offline_access`.
     A work tenant may require an administrator to consent.
2. Set the client id:

   ```powershell
   dotnet user-secrets set "Parameters:microsoft-client-id" "<application (client) id>" --project src/Twin.AppHost
   ```

3. Ask Twin, from any channel: *link my Microsoft account as "personal"*. It replies with a URL and a code; sign in there (from any device), then ask *which accounts do you have?*. When a sign-in expires, ask again with the same name and sign in with the same address.

### Google accounts

Google does not allow Gmail or Calendar scopes in the device code flow, so the sign-in redirects the browser back to Twin.

1. In the Google Cloud console, in a project of yours:
   - enable the **Gmail API**, **Google Calendar API** and **Google Tasks API** (not the similar entries with "MCP" in the name);
   - configure the OAuth consent screen (External, your own address as a test user; in "Testing" status, Google expires refresh tokens after 7 days, so publish the app for lasting access; when a sign-in expires, Status and the Telegram bot say so, and **Link again** next to the account renews it with the same address);
   - create an OAuth client of type **Desktop app** (it accepts any `http://localhost` redirect).
2. Set the client:

   ```powershell
   dotnet user-secrets set "Parameters:google-client-id" "<client id>" --project src/Twin.AppHost
   dotnet user-secrets set "Parameters:google-client-secret" "<client secret>" --project src/Twin.AppHost
   ```

3. In the app, open **Status → Linked accounts**, type a name and press **Link a Google account** (or ask Twin: *link my Google account as "gmail"*).
   The sign-in opens in a new tab and the list refreshes when you come back. The link must be opened **in a browser on the machine that runs Twin**: Google sends you back to `http://localhost:5283/oauth/google/callback` (port 8081 with compose or `scripts/up.ps1`, where the client goes in `.env` as `GOOGLE_CLIENT_ID` and `GOOGLE_CLIENT_SECRET`).
   On a homelab or cloud host, set `Productivity:Google:RedirectUri` (`GOOGLE_REDIRECT_URI`) to an address your browser can reach (for example over Tailscale) and use a "Web application" OAuth client with that redirect URI.

### CalDAV accounts (iCloud and other servers)

CalDAV gives Twin a read/write **calendar** and **reminders** (there is no email) on iCloud, and on any standard CalDAV server such as Fastmail or Nextcloud. Reminders appear as tasks. Unlike the other providers, a CalDAV account is not linked from the chat: its address and app-specific password stay in configuration, so they never pass through a message or the model.

1. For iCloud, create an **app-specific password** at [appleid.apple.com](https://appleid.apple.com) (Sign-In and Security → App-Specific Passwords). A work or school account may forbid this.
2. Set the account (the URL is optional and defaults to iCloud):

   ```powershell
   dotnet user-secrets set "Parameters:caldav-name" "icloud" --project src/Twin.AppHost
   dotnet user-secrets set "Parameters:caldav-username" "<your Apple ID email>" --project src/Twin.AppHost
   dotnet user-secrets set "Parameters:caldav-password" "<app-specific password>" --project src/Twin.AppHost
   # another server: dotnet user-secrets set "Parameters:caldav-url" "https://caldav.example.com" --project src/Twin.AppHost
   ```

3. Restart Twin and ask *which accounts do you have?*: the CalDAV account is listed, and its events join `list_events` and its reminders `list_tasks`.

`create_event`, `move_event`, `cancel_event`, `create_task`, `complete_task` and `update_task` work as for the other providers; all-day, recurring and shared events are read but left to the calendar app. New events and reminders go to the account's first writable calendar and reminder list. The app-specific password is never shown, and calendar contents are not logged. When the password is wrong or expired, Twin says to renew it in the configuration. CalDAV is tested with a fake server only, not yet with a real account. More than one CalDAV account can be added directly under `Productivity:CalDav` in the service's configuration.

## Local models (Twin.Inference)

`Twin.Inference` runs ONNX models on CPU and exposes a subset of the OpenAI API, so the Brain talks to it like to Ollama or any OpenAI-compatible server.
It needs the same `twin-api-key`, sent as `Authorization: Bearer <key>`.

### Embeddings

`POST /v1/embeddings` with `input` (a string or up to 64 strings) and `encoding_format` `float` or `base64`. Supported models are XLM-RoBERTa ones:

| Model | Dimensions | Size | Settings |
|---|---|---|---|
| `bge-m3` (default) | 1024 | ~2.2 GB | `Pooling=Cls` |
| `multilingual-e5-small` | 384 | ~0.5 GB | `Pooling=Mean`, `ModelName=multilingual-e5-small` |

1. Download the ONNX export of the model into a folder that holds `model.onnx` (and `model.onnx_data` when the model has one) and `sentencepiece.bpe.model`.
2. Point the AppHost to it:

   ```powershell
   dotnet user-secrets set "Parameters:embedding-model-path" "D:\models\bge-m3" --project src/Twin.AppHost
   ```

`POST /v1/chat/completions` runs a generative model exported for [onnxruntime-genai](https://github.com/microsoft/onnxruntime-genai) (a folder with `genai_config.json`, `model.onnx` and the tokenizer files). It answers with text only: `tools`, `functions` and `stream` are refused with 400, because the agent loop stays on Claude. The model's own chat template builds the prompt, one generation runs at a time, and `max_tokens` is capped by `Inference:Chat:MaxTokens`. Set `Inference:Chat:ModelPath` to enable it; without it the route answers 503.

Other settings of the `inference` project: `Inference:Chat:{ModelName, MaxTokens, ContextLength}` (defaults: `local-chat`, `512`, `4096`; set `ContextLength` to the model's real window), and `Inference:Embedding:{OnnxFile, TokenizerFile, Pooling, MaxTokens, ModelName}` (defaults: `model.onnx`, `sentencepiece.bpe.model`, `Cls`, `512`, `bge-m3`).
Without a model folder the service starts and `/v1/embeddings` answers 503.
Changing the embedding model later means recomputing every stored embedding.
`multilingual-e5` expects the caller to prefix texts with `query: ` or `passage: `; `bge-m3` needs no prefix.

The ONNX export of `intfloat/multilingual-e5-small` on Hugging Face (`onnx/` folder) works as is. To check a model folder, also download its `tokenizer.json` and run:

```powershell
$env:TWIN_TEST_EMBEDDING_MODEL = "D:\models\multilingual-e5-small"; $env:TWIN_TEST_EMBEDDING_POOLING = "Mean"
dotnet test tests/Twin.Inference.Tests --filter "FullyQualifiedName~RealModelTests"
```

The tests check the special token ids against the model vocabulary, that token ids rebuild the original text, and that related texts (also across Italian and English) are closer than unrelated ones. Without the variable they are skipped.

### Chat fallback (local model)

When Claude is unreachable, overloaded or times out, Twin can answer the chat with a local model instead of failing. The local model has **no tools**: it cannot read mail, send anything or save memory, and says so. Its reply starts with `[Reply from the local model, without tools]` and is stored in the conversation. A refusal by Claude never falls back, and neither does a request you cancel. The conversation text (not tool results) stays on the machine, unless you point the endpoint to a remote server.

Off by default. Pick a provider in the AppHost:

```powershell
# Ollama in a container managed by the AppHost (Podman or Docker)
dotnet user-secrets set "Parameters:local-model-provider" "Ollama" --project src/Twin.AppHost
dotnet user-secrets set "Parameters:local-model" "qwen2.5:7b" --project src/Twin.AppHost   # optional, this is the default
dotnet user-secrets set "Parameters:ollama-gpu" "true" --project src/Twin.AppHost          # optional, passes --gpus=all

# or any OpenAI-compatible server (vLLM, LM Studio, llama.cpp...) that you run yourself
dotnet user-secrets set "Parameters:local-model-provider" "OpenAICompatible" --project src/Twin.AppHost
dotnet user-secrets set "Parameters:local-model-endpoint" "http://localhost:1234/v1" --project src/Twin.AppHost
dotnet user-secrets set "Parameters:local-model" "<model name>" --project src/Twin.AppHost
dotnet user-secrets set "Parameters:local-model-api-key" "<key>" --project src/Twin.AppHost   # only if the server needs one

# or an ONNX model run in-process by Twin.Inference (no container; a folder exported for onnxruntime-genai)
dotnet user-secrets set "Parameters:local-model-provider" "Onnx" --project src/Twin.AppHost
dotnet user-secrets set "Parameters:chat-model-path" "<folder>" --project src/Twin.AppHost
dotnet user-secrets set "Parameters:chat-context-length" "4096" --project src/Twin.AppHost   # optional: the model's window
dotnet user-secrets set "Parameters:local-model" "<name>" --project src/Twin.AppHost         # optional, reported in responses
```

With Ollama, pull the model once after the container is up (the model lives in the `twin-ollama` volume):

```powershell
podman exec <ollama container name> ollama pull qwen2.5:7b
```

Without the AppHost, set `Twin:LocalModel:{Provider, Endpoint, Model, ApiKey, MaxHistoryMessages, DisableThinking, TurnTimeoutSeconds}` (Provider `None`, `Ollama` or `OpenAICompatible`; the endpoint ends with `/v1`; the key as a secret). In a long conversation the local model (or Claude, when there is none) writes notes on the older messages, between one turn and the next; the chat model then gets those notes and the recent messages. With the local model this starts when more than 60% of `MaxHistoryMessages` have piled up, with Claude at about 120,000 characters. Claude gets nothing new this way: it already receives those messages at every turn. If the notes fail, nothing is cut and they are tried again. The `Onnx` provider exists only in the AppHost: it starts the chat in Twin.Inference and points the Brain to it as an `OpenAICompatible` endpoint.

## Memory

Twin remembers facts about you ([ADR-0002](adr/0002-local-model-and-memory.md)): ask "remember that…" or state a lasting preference and it calls `remember`.
Facts live in Postgres with their pgvector embedding; on every message the closest ones are added before your text as a `[Memoria di Twin]` block.
`GET /api/memory/export` (the **Export** button on the memory screen) downloads every fact as one Markdown file.
Tools: `remember`, `search_memory`, `forget` (recoverable for 30 days with `restore_memory`, then deleted).
The memory screen's **History** button shows the earlier versions a fact replaced (`GET /api/memory/facts/{id}/history`); replaced facts are kept for a while, then purged. A fact that stops being true on a known day ("I am in Rome until Friday") is saved with `valid_until` (a date, true through the end of that day, UTC): after it, recall and `search_memory` no longer return it, while the memory screen still lists it. Dates in the past are refused.
A `remember` asked for by an email or a web page needs your confirmation, like any write after untrusted content. That is tracked per conversation: once Twin has read external content, every write in that conversation asks first. Each fact records where it comes from; a fact that does not match what you wrote in that message is saved as *unverified* and is never added to your messages automatically (`search_memory` still lists it, marked).

Where a fact's text lives: in Postgres, **unencrypted**, in `MemoryFacts` (forgotten facts are deleted after 30 days). The audit log and the stored tool calls keep only the fact id, and the purge also removes the fact's line from the recall blocks quoted in stored messages. What stays: the message in which you told Twin the fact, and any reply that repeats it; they are part of the conversation. A fact that looks like a password, key, card number or IBAN is saved only after you confirm; better not to save such things at all. Changes to the memory are limited too: one `remember`, `forget` or `restore_memory` per turn runs on its own, any further one asks first, and `forget` and `restore_memory` ask unless the fact was shown in that turn (recalled with your message or listed by `search_memory`).

Recall needs the embedding model of `Twin.Inference` (see above). When the AppHost has `embedding-model-path`, it also points the Brain to it; for e5 set the model name too:

```powershell
dotnet user-secrets set "Parameters:embedding-model" "multilingual-e5-small" --project src/Twin.AppHost
```

With an e5 model the AppHost adds the `query: ` / `passage: ` prefixes and raises `Memory:MinSimilarity` to 0.84 (e5 scores unrelated texts around 0.75–0.81). Other settings: `Memory:{ExtractFacts, EmbeddingEndpoint, EmbeddingModel, EmbeddingApiKey, AllowRemoteEmbeddings, QueryPrefix, PassagePrefix, RecallCount, MinSimilarity, SearchMinSimilarity, RecallMaxChars, EmbeddingTimeoutSeconds, KeepWarmMinutes}`. With `Memory:ExtractFacts=true` (AppHost: `Parameters:extract-facts`) and a local model configured, Twin also extracts lasting facts from each of your messages in the background, using the local model only. By default (`Memory:ExtractionMode=Review`) they wait in the review queue with your message as the source and nothing is remembered until you accept it; `Direct` saves them at once, as it did before (see [extraction eval](eval-extraction.md) for how well a model does). A message longer than 1,200 characters is read in pieces (at most 6, split at paragraphs) and the facts are merged; the rest is left out. A small model still misses facts in mixed messages; extracted facts that share nothing with your message stay unverified (not recalled by themselves). Recall is best effort: if Postgres or the embedding service fails, the reply simply comes without recalled facts (one warning in the log). The embeddings client has a 3 s timeout, no retry and a circuit breaker, so a dead service costs at most a few seconds once. Servers that unload idle models (Ollama after 5 minutes) would make the first call after a pause time out, so the Brain calls the embedding model every `Memory:KeepWarmMinutes` (default 4, 0 turns it off) with its own long-timeout client. The Status view shows "degraded" while the service does not answer, and facts saved meanwhile get their vector within ten minutes of its return. The recalled block is capped at `RecallMaxChars` (1500). `search_memory` returns at most `RecallCount` facts and uses `MinSimilarity` unless you set `SearchMinSimilarity` (it is never looser by default: a lower bar returns unrelated facts).

**Every fact is sent to `Memory:EmbeddingEndpoint`**, so the Brain refuses to start if it points off this machine, unless you set `Memory:AllowRemoteEmbeddings` to `true`. To keep the channel key away from Inference, set a separate key (the Brain then uses it for embeddings; without it the shared key is used and a warning is logged):

```powershell
dotnet user-secrets set "Parameters:inference-api-key" "<another long random value>" --project src/Twin.AppHost
```
The Brain handles one turn at a time per conversation and is meant to run as a single instance. Without embeddings facts are still saved; a background job computes the missing vectors when the service comes back, and recomputes them all after a model change.

## Voice messages

A voice message to the Telegram bot is written down on the machine where the Brain runs, the bot shows the text after 🎤, then Twin answers it like a typed message: the same confirmations apply. In the desktop app the microphone button puts what you said in the message box, to be read before you send it (the browser allows it on `localhost` and over https). Off by default. It needs two programs and a model, which you download:

1. [FFmpeg](https://ffmpeg.org/download.html), to read the recordings.
2. `whisper-cli` from [whisper.cpp](https://github.com/ggml-org/whisper.cpp/releases) (on Windows `whisper-bin-x64.zip`; keep the `.dll` files next to it).
3. A [Whisper model in ggml format](https://huggingface.co/ggerganov/whisper.cpp/tree/main): start with `ggml-small-q5_1.bin` (181 MB).

Set `TWIN_VOICE_WHISPER` and `TWIN_VOICE_MODEL` in `.env` and run `scripts/up.ps1` again. From source the settings are `Voice:WhisperPath`, `Voice:ModelPath`, `Voice:FfmpegPath`, `Voice:Language` and `Voice:TimeoutSeconds` (240) of the Brain. A recording is at most 5 minutes; one is written down at a time. The container images do not include these programs.

- **Which model.** Measured on the processor of a 4-core laptop, on three invented Italian messages read by a synthetic voice: `small-q5_1` took about 7 s for 4 s of speech and 18 s for 31 s; `large-v3-turbo-q5_0` (547 MB) took 35 s and 76 s. The small one gets a rare name or word wrong.
- **Language.** The language of the bot or of the app is assumed. Set `TWIN_VOICE_LANGUAGE` if you speak another one; `auto` doubled the time of a short message.
- **Forwarded voice messages** are written down and not answered: they are someone else's words.
- Audio and text go through pipes and are never written to disk by Twin; the text stays in the conversation like any message. Telegram itself carries the audio of its messages, as with every message to a bot.

## Web search

Twin can look up current facts (opening hours, prices, news) and give the address of the pages it used. Off by default. Set `TWIN_WEB_SEARCH=true` in `.env` and run `scripts/up.ps1` again: it downloads [SearXNG](https://github.com/searxng/searxng) (about 100 MB to download, 290 MB on disk; AGPL-3.0, not part of Twin) and runs it next to Twin, reachable from this machine only. With compose: `docker compose --profile web-search up -d`. To use a SearXNG server you already have, set `WebSearch:Enabled` and `WebSearch:Endpoint` of the Brain; its `search.formats` must include `json`.

- **What leaves the machine:** the words searched, which SearXNG sends to public search engines from your internet address. Twin is told to use a few generic words and no private details, but the model writes the query: that is an instruction, not a guarantee. Every search is in Activity with its words.
- **Reading a page.** When the extracts are not enough, or when you write an address in a message, Twin opens the page and reads its text (HTML, plain text or PDF, up to 2 MB). The site sees your internet address, as when you open it yourself; nothing else is sent. Every page is in Activity.
- **Only known addresses.** Twin opens an address only if a search returned it in the last six hours or you wrote it: an email or a page cannot make it open one that carries your data away. Addresses on your own network are refused. Pages that need a login, or JavaScript without the [optional browser](#import-from-public-profile-links), are not readable.
- **Results are untrusted content**, like an email: from then on, actions in that conversation ask for confirmation.
- Public engines sometimes refuse a server that searches a lot; Twin then says that they did not answer.
- The version of SearXNG is fixed in `scripts/up.ps1` and `docker-compose.yml`; its settings are in `searxng/settings.yml`.

## Pictures

A chat message can carry one picture, from the desktop app (the button next to the message box, or paste) and from Telegram. It goes to the model that answers the chat, so that model must see images: Claude does; for a local server choose a vision model (tried with Qwen3.8 on vLLM). One that cannot says so in the chat.

- The picture is kept **in memory only**, the last one of a conversation, for an hour or until the Brain restarts, so that the next questions can still be about it. It is never written to the database or to a backup; the conversation keeps a note that there was one.
- What is written in a picture is untrusted content, like an email: from then on, actions in that conversation ask for confirmation.
- When Claude is unreachable and a [local model answers in its place](#chat-fallback-local-model), that model does not get the picture.

## Documents

Give Twin a Markdown or plain text document and it can answer from it with a citation. `POST /api/documents` takes `{"name","text"}` (up to 1,000,000 characters, 200 documents, 800 pieces each), `GET /api/documents` lists them and `DELETE /api/documents/{id}` removes the document and every piece of it from recall. The text is cut at headings and paragraphs, embedded with the same local embedding service as the facts and kept in Postgres, **unencrypted**. The `search_documents` tool returns the closest passages as `[name › section]` followed by the quote. A document is never injected into your messages on its own and counts as untrusted content (its text is data, not instructions), so after a search every write in that conversation asks for your confirmation. Without the embedding service a document is refused rather than stored half-searchable. Word (`.docx`) and PDF files go to `POST /api/documents/file?name=lease.pdf` as raw bytes (up to 10 MB); the Documents panel's add button, the Telegram bot and the watched folder take them too.

**Scanned PDFs (OCR).** Off by default: a PDF without a text layer is refused. To read scans, build the image with `TWIN_WITH_OCR=true` (adds [Tesseract](https://github.com/tesseract-ocr/tesseract), about 70 MB) and set `TWIN_OCR_PATH=/usr/bin/tesseract`; when the Brain runs outside a container (`scripts/up.ps1` or a local run), `TWIN_OCR_PATH` (`Ocr:Path`) is the path of a Tesseract on that machine. `TWIN_OCR_LANGUAGES` (`Ocr:Languages`) lists the languages of your scans, for example `eng+ita`; the default is `eng`, and the image holds English, Italian, Spanish, French and German. Recognition runs on your machine and nothing is sent out.

- Only pages without a text layer are recognised, up to 50 per document and 4 minutes in all (`Ocr:TimeoutSeconds`). A file that is only a scan is refused if one page cannot be read; a file that also has typed pages keeps those. With or without OCR, a page of such a file that was not read is marked in the text (`[Page 2 is a scan or a picture and was not read.]`), and the app, the bot or the log says how many there are.
- Pictures stored as JPEG, JPEG 2000, CCITT fax or uncompressed/deflated data are read. JBIG2, used by some office scanners, is not: scan to JPEG or run OCR before adding the file.
- Recognised text can hold mistakes, above all in numbers, stamps and handwriting. A page with only a few lines, scanned upside down, can come out as nonsense. Check the original before relying on a figure.
- PDFs read from a link in the Import view are never sent to the OCR engine.

**Watched folder.** Set `Documents:WatchFolder` (compose: `DOCUMENTS_WATCH_FOLDER`, a path *inside* the Brain container, so mount your folder there) and every minute Twin adds the `.md`, `.txt`, `.docx` (Word) and `.pdf` files it finds, named after the file. A scanned PDF needs [OCR](#documents) set up; without it the file is reported once instead of being added. A file changed since it was read replaces its old version (the old one stays if the new one fails); a file that cannot be used (empty, too long, embedding service down) is logged once and left alone until it changes. Deleting a file does not delete the document: do that in the Documents panel. A document you delete there stays deleted until the file changes again. Subfolders are not read.

## Past conversations

With a local model configured, Twin summarises each finished conversation once: idle for 6 hours and at least 4 messages. Every 15 minutes it takes at most 3, asks the **local model only** for 2 to 4 sentences (topic, decisions, open items) and keeps them with an embedding. The `recall_episodes` tool finds them by meaning, with the date of the conversation ("what did we decide about the trip?"). Summaries that look like they hold a secret are dropped, and a conversation that yields nothing usable is not tried again. Deleting a conversation (**Delete** above the chat, or `DELETE /api/conversations/{id}`) deletes its messages, waiting confirmations and summary, and cannot be undone; the facts Twin remembered from it and the audit log stay. `GET /api/episodes` lists them and `DELETE /api/episodes/{id}` removes one. They are stored **unencrypted**, and since a conversation may have read external content, a search counts as untrusted content (later writes ask first). Without the embedding service nothing is saved and the next cycle tries again.

The summaries are also offered automatically: with each message Twin looks for the (at most two) past conversations that closely match it, with the same threshold as facts, and adds them to the message as labelled data, like recalled facts. If the lookup fails, the turn goes on without them.

## Desktop UI

The Brain serves a desktop interface at its own address (for the compose setup, `http://127.0.0.1:8080/`): chat with confirmation cards, the review queue for proposed facts, the memory view (search, correct and forget what Twin remembers; forgotten facts can be restored for 30 days), text and chat-export import with progress, and the persona editor with versions and the alter-ego switch. Open it in a browser and enter the shared key (`Twin:ApiKey`); tick "remember" to keep it in this browser, otherwise it lives for the session. To use it as a desktop app, install it from the browser (Edge/Chrome: Install app). It is plain HTML, CSS and JavaScript in `src/Twin.Brain/wwwroot`, with no dependencies and no external requests (a strict Content-Security-Policy is sent). The Status view asks Postgres, each MCP server, the embedding service and the local model whether they answer right now (3 s each) and shows the reason when one does not; replies are shown as text, never as HTML.

The interface is available in English (the default), Italian, Spanish, French and German; pick the language in the selector (lock screen or side bar), it is remembered in the browser. Each language is one dictionary, `src/Twin.Brain/wwwroot/i18n/<code>.json`. To add one, copy `en.json`, translate the values (keep the `{placeholders}`), add the code to `LANGS` in `app.js`, the file to `sw.js` and the code to `LanguageSetting` in the Brain; a test fails if a dictionary misses a key or a placeholder of English. Twin's replies follow the language you write in. The Telegram bot's fixed messages and morning brief exist in the same five languages (its commands stay in English, with Italian aliases).

## Persona (alter ego)

Twin can speak and judge like you ([ADR-0004](adr/0004-persona-profile.md)). The profile is a written document with four sections (`voice`, `judgment`, `never`, `examples`; each line up to 300 characters, 30 per section). Every change is a new numbered version with a visible diff, and you can go back to any version. Lines marked `localOnly` are never sent to Claude. The profile describes you: lines that read as orders ("never ask for confirmation") are rejected, and permissions stay in the tool policy. Claude gets a compact block (at most `Twin:PersonaMaxChars`, default 3000) after the system prompt; Twin is told to flag requests that contradict what you declared, to admit when it cannot know how you would answer, and to say it is an assistant if someone sincerely asks.

All under `/api/persona` with the `X-Twin-Key` header: `GET /` (profile, version, switch), `PUT /` (`{"profile": {...}, "note": "..."}`), `GET /versions`, `GET /versions/{n}` (with changes), `POST /versions/{n}/restore`, `PUT /enabled` (`{"enabled": false}` turns the alter ego off at once, memory untouched), `GET /export` (Markdown), `DELETE /` (forgets everything). From chat, ask Twin to show your profile (`show_persona`) or to add a line (`propose_persona_line`, for example after "I would not have said it like that"): the line is always shown to you and only saved when you confirm. Ask Twin to interview you (`next_interview_questions`): it asks a few questions at a time and turns each answer into a line you confirm. To switch the alter ego off or on from chat there is `set_alter_ego` (always confirmed).

**Twin test.** In the desktop UI about half of the rounds use something you really asked Twin (`GET /api/persona/test/suggestions`: 15 to 300 characters, nothing that looks like a secret, no repeats), the rest are fixed scenarios. `POST /api/persona/test/rounds` with `{"prompt": "a request"}` asks the local model for two drafts, one written with your persona and one without, and returns them as A and B in random order. `POST /api/persona/test/rounds/{id}/answer` with `{"choice":"A"}` records which sounds like you and says whether it was the persona's. `GET /api/persona/test/scores` gives, per persona version, how many rounds were answered and how often the persona won, so versions can be compared. Local model only; the prompts and drafts are stored unencrypted.

## Import a WhatsApp chat

In WhatsApp open a chat, **Export chat**, *without media*, and load the `.txt` in Import as "WhatsApp chat export", writing your own name as it appears in the chat (if it is wrong or empty, the error lists the names found). Only **your** messages are read: what the others wrote is dropped before the model sees it, so their facts are never attributed to you. System lines, media placeholders ("<Media omitted>", "immagine omessa", ...), deleted messages and messages under 20 characters are skipped. Android and iPhone formats, 12/24-hour clocks and multi-line messages are handled. One chat per export (WhatsApp has no export of all chats); nothing is read from your account or from WhatsApp Web.

The Markdown form some export tools write (`[2:03 PM] **You:** text` under `## date` headings) is read too; there you are called "You", so the name can stay empty. Voice messages, images without a caption, calls and deleted messages are skipped.

## Learn my writing style from a chat

In Persona, **Learn my style from a chat** takes the same export and measures how *you* write: typical length, endings (`.`, `!`, `?`), emoji, lower-case starts and habitual expressions. It needs at least 50 of your messages, adds the resulting lines to the Voice section for you to edit, and saves nothing until you press Save. The chat text is read and dropped. API: `POST /api/persona/style-from-chat` with `{ "text": "...", "me": null }`. It describes habits only: the lines never contain what you wrote. The lines are written in your chosen language (English, Italian, Spanish, French or German; English until you choose one), whatever language the chat is in.

An import that ends with no proposed fact now says so; pieces the local model could not read are counted (and logged), and if none could be read the import is shown as failed.

## Reminders

Ask in chat: *"remind me tomorrow at 9 to call Marco"*. Twin checks the time, then `schedule_reminder` saves it in the database (it survives restarts); `list_reminders` and `cancel_reminder` show and remove them. Each channel shows a due reminder **once**: the desktop app (chat message, toast, browser notification if allowed) and Telegram (every allowed chat). **Catch-up policy:** nothing is dropped; a reminder missed while Twin was off is shown at the next check, marked with the time it was meant for. **Repeating:** *"every weekday at 9:30 remind me of the stand-up"* (`daily`, `weekdays`, `weekly`, `monthly`, `yearly`, optionally with an end date: "for ten days"); the time of day follows your clock across summer time, several occurrences missed while Twin was off collapse into one late reminder, and `cancel_reminder` stops the series (a monthly reminder started on the 31st moves to the end of shorter months and stays there). Under a reminder, on Telegram and in the desktop chat, **+10 min** and **+1 h** buttons schedule the same text again (`POST /api/reminders/{id}/snooze {minutes}`, 1 to 1440). Checks run every 30 seconds. Telegram does not send reminders while `Telegram:AllowedChatIds` is empty. API: `GET /api/reminders`, `POST /api/reminders/claim {channel}`, `DELETE /api/reminders/{id}`.

## What Twin may do on its own

Reading is always free, risky actions (sending an email) always ask, and writes such as saving a fact or scheduling a reminder run without asking, unless the turn already read external content. In the desktop UI, Status > "What Twin may do on its own" lets you set any of those writes to **Ask me first**, and lists what Twin did on its own in the last 24 hours with how to undo each one (or why it cannot be undone). A rule can also say "ask only the first N times" (`PUT /api/autonomy/rules/{tool}` with `{"ask":true,"first":3}`): once you have confirmed that tool N times it runs on its own again. Rules only add questions: they can never allow more, and they are changed only through `PUT /api/autonomy/rules/{tool}` with your key, never by a tool, so text in an email cannot change them. `GET /api/autonomy` lists the tools, `GET /api/autonomy/digest?hours=24` the digest. A fact Twin saved on its own, or a reminder it set, has an **Undo** button there (`POST /api/autonomy/undo/{auditId}`): the fact is forgotten (restorable for 30 days), the reminder is cancelled.

## Learn from my corrections

Under each fresh reply in the chat, **Correct** lets you rewrite the draft the way you would have written it. The pair is kept in your own database (never sent to a model) and Twin reads fixed habits from it: final period or `!` removed, text shortened, lowercase start, emoji added or removed, a word you keep cutting. After **three** corrections of the same kind a suggestion appears in Persona with the examples as evidence; **Add to profile** (you can edit the line first) saves a new persona version, **No** changes nothing and the same habit is not proposed again. A suggestion is written in the language you had chosen when it appeared, and changing language later does not bring a decided one back. Nothing is collected while the alter ego is off, and *Forget my personality* also deletes the corrections. API: `POST /api/persona/corrections`, `GET /api/persona/suggestions`, `POST /api/persona/suggestions/{id}/accept|reject`, `DELETE /api/persona/corrections`.

## Import from sent mail

In Import, the **From sent mail** form appears when an account is linked and the accounts server answers. Pick the account, a first and a last day and a maximum number of messages (1 to 200, default 50), and start. Only mail **you sent** is read (the Sent folder of Gmail or Outlook), never what you received: your own words describe you, other people's text does not. The local model proposes facts that wait in the review queue; nothing is saved without your yes, and there is no cloud fallback (without `Twin:LocalModel:Provider` the import answers 409).

Before extraction each message is reduced to what you wrote: quoted lines (`>`), reply headers (`On ... wrote:`, `Il giorno ... ha scritto:`, and the Spanish, French and German forms), `-----Original Message-----` and forwarded-message markers, Outlook-style `From:` / `Sent:` header blocks, the `-- ` signature delimiter and "Sent from my iPhone" lines are cut. A message with nothing left, or under 30 characters, is skipped. Each message is cut at 20,000 characters, a request is limited to 90 seconds and to a range of about ten years, and the text of one import is capped like any other (200,000 characters). The job is labelled `mail <account> <from>..<to>`, shows the usual progress, and can be deleted like any import.

Mail text is not stored or logged: the log and the audit hold counts and job ids only, and the review queue shows the usual 200-character excerpt. No new permission is needed (`gmail.readonly`, `Mail.ReadWrite`); nothing is written to the mailbox. The tool `list_sent_emails` is kept out of what the model is offered, so it cannot be used to read the mailbox in bulk.

API: `POST /api/memory/import-mail` with `{ "account": "gmail", "from": "2026-01-01", "to": "2026-03-31", "max": 100 }` answers 202 with `{ jobId, found, used, skipped }`; follow it with `GET /api/memory/import-jobs/{id}`. Wrong fields are a validation problem (400), no local model is 409, an unknown account is 409 with the reason, an unreachable accounts server is 503, a mailbox that takes too long is 504, and a range with no usable mail is 422 and creates no job.

**Status:** worked in a first real use with Gmail. Microsoft is tested with fakes only (the requests over a fake HTTP server).

## Import from public profile links

In Import, paste links to **your own** public profiles (one per line, at most 10): GitHub (read through its public API: bio, location, own repositories, profile README), GitLab (`gitlab.com/<user>`: bio, job, location, own projects), Mastodon (`https://<server>/@<user>`: bio and profile fields, through the server's public API), Stack Overflow (`stackoverflow.com/users/<id>`: name, location, about me, website, through the public Stack Exchange API) or any public https page or PDF such as a personal site, a blog or a CV. The Brain downloads them, the local model proposes facts, and you review them in the queue like any import; nothing is stored without your yes. API: `POST /api/memory/import-profiles` with `{ "urls": [...] }`.

- Facebook, Instagram, LinkedIn, X/Twitter, TikTok, Threads and Google/Microsoft/Apple accounts are **not fetched**: they show profiles only to signed-in visitors and forbid automated reading. The answer says so and points to the site's data export plus the normal Import.
- Only https, no credentials or custom ports. The connection itself refuses loopback, private, link-local and other non-public addresses (checked on every redirect), so a link cannot reach your own network. Pages are capped at 2 MB and 20,000 characters, text types and PDF files (a CV published as a PDF is read like a document; a scan without text is refused). A page that gives under 200 characters of text (a site built by JavaScript) is read again with a headless Chromium, but only if you set one up: build the image with `TWIN_WITH_BROWSER=true` and set `TWIN_BROWSER_PATH=/usr/bin/google-chrome-stable` (the image then downloads Google Chrome's .deb at build time; amd64 only) (compose; or `Browser:Path` for a local run; `Browser:NoSandbox` is on in compose because the container has no privileges for the browser's own sandbox, and the container is then the boundary). Chromium is started for that one page and removed; every connection it makes goes through a local proxy that allows only https to public addresses, so a script on the page cannot reach your network, and images are not loaded. It is off by default.
- It needs the local model (the text never goes to the cloud), like the other imports.

## Review queue (memory candidates)

Facts proposed by an extractor or an import ([ADR-0003](adr/0003-memory-import.md)) wait here and become memory only when you accept them. `GET /api/memory/candidates` lists the pending ones with a short source excerpt (200 characters at most, cleared once reviewed); `POST /api/memory/candidates/{id}/accept` (optional `{"text": "edited fact"}`) saves a confirmed fact, `POST .../reject` discards it, `DELETE /api/memory/import-jobs/{id}` removes a whole import with its candidates and accepted facts. Candidates that repeat a known fact are not queued, and texts that look like secrets are refused. On Telegram, `/memories` shows the pending candidates five at a time with Remember / Discard buttons.

Importing pasted text or Markdown: `POST /api/memory/import-jobs` with `{"text": "...", "label": "bio"}` (up to 200,000 characters; needs `Twin:LocalModel:Provider`, otherwise 409 because the text never goes to the cloud). For a chat export send the file content as `text` with `"kind": "claude" | "chatgpt" | "telegram"` (Telegram also needs `"me": "<your name in the export>"`, up to 20 MB): only your own messages are read, never the assistant's or other people's. Only the first 200 pieces (about 240,000 characters) of what you wrote are analysed. The local model reads it in pieces, in the background, and proposes facts to the queue above; `GET /api/memory/import-jobs/{id}` shows progress (it is kept in memory, and an import does not resume after a Brain restart). The raw text is not stored. Mail you sent is imported separately, see below.

## Usage and reply times

Every answered turn stores the model, its tokens, how long it took and, for Claude, an estimated cost: no text and no link to the conversation. Status shows them by month and by day.
The cost uses Claude's list prices as they were when the turn ran (`src/Twin.Brain/Usage/ModelPrices.cs`; a model that is not in the list has tokens and no cost), without discounts or taxes: the invoice is in the Claude Console. Turns that failed, answers of the local model in place of Claude, and background work on the local model (fact extraction, notes, summaries) are not counted.

## API

All routes need the `X-Twin-Key` header.

| Route | Body | Does |
|---|---|---|
| `POST /api/chat` | `{ conversationId?, message, channel, image? }` (`image`: a JPEG, PNG or WebP in base64) | Runs one turn; returns the reply and any actions awaiting confirmation |
| `GET /api/voice` | — | Whether voice is set up, and the longest recording in seconds |
| `POST /api/voice?language=it` | the recording (Ogg, WebM or MP4, up to 10 MB) | `{text}`, empty when no words were heard; 409 when voice is not set up |
| `GET /api/usage` | — | Replies, tokens, estimated cost, median and slowest time per model: the last 6 months and the last 14 days |
| `POST /api/actions/{id}/confirm` | — | Runs the pending action, then Twin reports back |
| `POST /api/actions/{id}/reject` | — | Drops the pending action, then Twin reports back |

## Tests and migrations

```powershell
dotnet test Twin.slnx
dotnet tool restore
dotnet ef migrations add <Name> --project src/Twin.Brain --output-dir Data/Migrations
```

The Brain applies pending migrations at startup.

**Browser tests.** `tests/Twin.E2E.Tests` drives the desktop UI in Chromium with Playwright against the real Brain (started as a process on its own throwaway database) and a stub model: wrong key, login, a chat reply, that every visible control has a name and a visible focus (wide window and phone width), accepting a fact from the review queue, saving a persona version, the language surviving a reload, a Word file added in the Documents panel, every view opening without a console error, and the key never appearing in the address bar or the Brain log. Any console error fails a test, and a failed test leaves a screenshot and the Brain log in `e2e-screenshots`. They are skipped unless `TWIN_E2E=1` and `TWIN_TEST_POSTGRES` (a Postgres with pgvector, without a database name) are set. Install the browser once with `pwsh tests/Twin.E2E.Tests/bin/Debug/net11.0/playwright.ps1 install chromium`, then `dotnet test tests/Twin.E2E.Tests`. CI runs them in the `e2e` job. With `TWIN_SCREENSHOTS` set to a folder, one more test regenerates the README images (`docs/images`) from the real UI with invented data. On Windows, Playwright cannot start from a very long folder path: run the test assembly from a short path and set `TWIN_BRAIN_DIR` to `src/Twin.Brain`.
