# Architecture

One **Brain** holds everything that matters (the agent loop, memory, persona, policy, audit); channels and tools are thin
services around it. The decisions behind it are in the ADRs ([0001](adr/0001-base-architecture.md) base,
[0002](adr/0002-local-model-and-memory.md) local model and memory, [0003](adr/0003-memory-import.md) import,
[0004](adr/0004-persona-profile.md) persona).

## Services

```mermaid
flowchart LR
  subgraph clients[Channels]
    ui[Desktop UI<br/>wwwroot, PWA]
    tg[Twin.Telegram<br/>long polling]
    cli[Twin.Cli]
  end

  subgraph brain[Twin.Brain :8080]
    api[REST API + SSE<br/>key / device token]
    agent[Agent loop<br/>tool policy, confirmations]
    mem[Memory<br/>facts, documents, episodes]
    per[Persona + Twin test]
    jobs[Background jobs<br/>embeddings, extraction,<br/>episodes, import]
  end

  pg[(Postgres + pgvector)]
  prod[Twin.Mcp.Productivity<br/>MCP: mail, calendar, tasks]
  claude[Claude API]
  local[Local model<br/>vLLM / Ollama, OpenAI-compatible]
  emb[Embedding service<br/>Ollama / Twin.Inference]
  ms[Microsoft Graph / Google APIs]

  ui --> api
  tg --> api
  cli --> api
  api --> agent
  agent --> mem
  agent --> per
  agent -->|tools| prod
  prod --> ms
  agent -->|Provider=Claude| claude
  agent -->|Provider=Local, fallback| local
  jobs --> local
  mem --> emb
  brain --> pg
  prod --> pg
```

| Service | Role | Data |
|---|---|---|
| `Twin.Brain` | Agent loop, REST API, UI files, background jobs, audit | database `twindb` |
| `Twin.Mcp.Productivity` | MCP server for mail, calendar and tasks of linked Microsoft and Google accounts | database `productivitydb` (tokens encrypted with `TOKEN_ENCRYPTION_KEY`) |
| `Twin.Telegram` | Telegram channel: chat allowlist, confirmation and review buttons, reminders, morning brief | none (the Brain keeps the chat-to-conversation mapping) |
| `Twin.Cli` | Command-line channel | none |
| `Twin.Inference` | Optional ONNX embeddings and chat behind an OpenAI-compatible API | model files |
| Postgres | One server, two databases, pgvector for the vectors | volume `twin-postgres` |

Everything is published on `127.0.0.1` only; remote access is a separate decision (Tailscale or an HTTPS proxy, see [deploy.md](deploy.md)).

## A chat turn

```mermaid
sequenceDiagram
  participant C as Channel
  participant B as Brain
  participant M as Memory
  participant L as Model (Claude or local)
  participant T as Tools (MCP, memory, reminders)
  C->>B: message (key or device token)
  B->>M: closest facts (embedding search)
  B->>L: system prompt + persona + history + facts + message
  loop until a final answer
    L->>B: tool call
    B->>B: policy: run, or propose and wait for a yes
    B->>T: execute (audited)
    T-->>B: result (untrusted if it came from outside)
    B->>L: tool result
  end
  L-->>B: reply
  B-->>C: reply, pending confirmations, facts shown (streamed as events)
```

Rules that shape it:

- **Tool policy** (`ToolPolicy`): read runs; write runs unless the conversation has read external content or the user set the tool to *ask first*; dangerous always asks. A confirmation is a separate request (`/api/actions/{id}/confirm`) outside the model's reach, and it executes exactly once.
- **Untrusted content** (email, web, documents, past-conversation summaries) is data, never instructions, and raises the conversation's flag.
- **Provenance**: a fact the model saves that does not match the user's words is *unverified* and never recalled by itself.
- One turn at a time per conversation; the Brain is meant to run as a single instance.

## Where data goes

| Data | Stored in | Leaves the machine? |
|---|---|---|
| Messages, replies | Postgres (`twindb`) | Sent to Claude when `Twin:Provider=Claude`; never with `Local` |
| Facts, documents, episodes | Postgres, unencrypted, with pgvector embeddings | Facts and persona lines marked for the cloud may be in a Claude request; the text of a fact is sent to the embedding endpoint (local unless `AllowRemoteEmbeddings`) |
| Persona versions | Postgres | Lines marked local-only never go to Claude |
| Audit log | Postgres; inputs a tool marks sensitive (a fact's text) are not stored | No |
| Mail, calendar, tasks | Not stored: fetched on demand through Microsoft Graph / Google | Results go to the model that reads them |
| Web searches (off by default) | Postgres (audit log and conversation) | The words searched go to public search engines through a local SearXNG; a page Twin opens sees the address of the machine |
| Account tokens | `productivitydb`, encrypted | No |
| API keys | `.env` / environment only | No |

Extraction, imports, summaries of conversations and the Twin test use the **local model only**.

## Background jobs (in the Brain)

| Job | Every | What |
|---|---|---|
| Memory maintenance | 10 min | Computes missing or outdated vectors; purges forgotten facts after 30 days |
| Fact extraction | per message (queue) | Local model proposes facts, by default into the review queue |
| Episodes | 15 min | Summarises finished conversations (local model), 3 per run |
| Import | on demand | Reads pasted text, chat exports, profile pages; proposes facts |
| Embedding keep-warm | 4 min | Keeps the embedding model loaded |
