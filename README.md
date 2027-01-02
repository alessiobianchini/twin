<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/brand/twin-logo.svg">
  <img src="docs/brand/twin-logo-light.svg" alt="Twin" width="340">
</picture>

### You, one step ahead.

A self-hosted personal AI assistant with long-term memory that thinks and writes like you.

[![CI](https://github.com/alessiobianchini/twin/actions/workflows/ci.yml/badge.svg)](https://github.com/alessiobianchini/twin/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-8B5CFF)](LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11-3CF2FF)](https://dotnet.microsoft.com/)

[Quick start](#quick-start) · [User guide](docs/user-guide.md) · [Reference](docs/reference.md) · [Architecture](docs/architecture.md) · [Roadmap](docs/roadmap.md)

</div>

<p align="center"><img src="docs/images/chat.png" alt="The Twin desktop interface: a chat" width="860"></p>

Most assistants forget you when the chat ends. Twin keeps a memory you can read and correct, learns your style from your own messages, and handles email, calendar, tasks and reminders under rules you control. It runs on your machine, with Claude or with a local model.

## Why Twin

- **Memory you can audit.** Facts live in your own Postgres, each with its source, history and optional expiry. Search, edit or forget them at any time.
- **It sounds like you.** A written, versioned persona, learned from your messages and your corrections. A blind test tells you whether it is getting closer.
- **Autonomy with brakes.** Reading is free, risky actions always ask, and every tool call is audited. Once a conversation has read an email or a web page, every write asks first.
- **Cloud or local.** Use Claude, or any OpenAI-compatible model (vLLM, Ollama, LM Studio, llama.cpp). With a local model, nothing has to leave your machine.
- **One memory, many channels.** A desktop web app you can install, a Telegram bot and a command line, in English, Italian, Spanish, French and German.

<table>
<tr>
<td width="50%"><img src="docs/images/memory.png" alt="The memory screen: saved facts with their source"></td>
<td width="50%"><img src="docs/images/review.png" alt="The review queue: a proposed fact waiting for a yes"></td>
</tr>
<tr>
<td align="center"><sub><b>Memory</b>: everything Twin knows, editable</sub></td>
<td align="center"><sub><b>To review</b>: nothing imported is remembered without your yes</sub></td>
</tr>
</table>

## Quick start

You need Docker (or Podman) with Compose, and either an [Anthropic API key](https://platform.claude.com/) or a local model that supports tool calling.

```bash
git clone https://github.com/alessiobianchini/twin.git
cd twin
cp .env.example .env          # fill in the empty required values; openssl rand -base64 32 makes good keys
docker compose up -d --build
```

Open <http://127.0.0.1:8080/> and enter the `TWIN_API_KEY` from your `.env`. Status shows what is configured and whether each part answers.

**On Windows**, two scripts do the same with Docker or Podman, and generate the secrets for you:

```powershell
powershell -File scripts/init-env.ps1
powershell -File scripts/up.ps1
```

**Without a cloud model**, set `TWIN_PROVIDER=Local` and the `LOCAL_MODEL_*` values in `.env`: see [deploy](docs/deploy.md#without-a-claude-key-a-local-model). To run from source with Aspire, see the [reference](docs/reference.md#run-from-source).

> [!IMPORTANT]
> Twin listens on `127.0.0.1` only, and should stay that way. For remote access use Tailscale or a TLS reverse proxy: see the [production checklist](docs/deploy.md#production-checklist).

## How it works

```mermaid
flowchart LR
  ui[Desktop app] --> brain
  tg[Telegram] --> brain
  cli[Command line] --> brain
  brain["<b>Brain</b><br/>agent loop · policy · persona<br/>memory · audit"]
  brain --> model[Claude or a local model]
  brain --> pg[(Postgres + pgvector)]
  brain --> mcp[MCP tools<br/>mail · calendar · tasks]
```

One Brain owns the conversation, the memory and the rules. Channels and tools are thin services around it, and tools speak the [Model Context Protocol](https://modelcontextprotocol.io/). Built with .NET 11, Aspire, EF Core and PostgreSQL. The [architecture](docs/architecture.md) page has the details, and the [decision records](docs/adr/) explain why.

| Path | What |
|---|---|
| `src/Twin.Brain` | Agent loop, tool policy, memory, persona, audit log, REST API and the desktop UI |
| `src/Channels` | Telegram bot and command line |
| `src/Mcp/Twin.Mcp.Productivity` | MCP server for email, calendar and tasks (Microsoft, Google and CalDAV/iCloud) |
| `src/Twin.Inference` | Optional local ONNX models behind an OpenAI-compatible API |
| `src/Twin.AppHost` | Aspire orchestration for development |

## Project status

Twin is **pre-1.0**: it works and is well tested, but expect changes. Know these limits before you rely on it:

- One user per instance. No SSO, no multi-tenant mode, no compliance certification.
- Every Google tool (mail, calendar, tasks, sent-mail import) has been run with a real account. Telegram has had a first successful use with a real bot; its full list is still open. Microsoft is covered by automated tests only.
- Facts, documents and conversations are stored unencrypted in Postgres: encrypt the disk and the backups.
- Voice messages and the microphone need [programs you install](docs/reference.md#voice-messages). Voice in the room and home automation are planned, not built.

What comes next is on the [roadmap](docs/roadmap.md).

## Documentation

| You want to | Read |
|---|---|
| Use Twin | [User guide](docs/user-guide.md), [Troubleshooting](docs/troubleshooting.md) |
| Install and operate it | [Deploy](docs/deploy.md), [Reference](docs/reference.md) |
| Understand or change it | [Architecture](docs/architecture.md), [Decision records](docs/adr/), [Contributing](CONTRIBUTING.md) |
| Evaluate it for an organisation | [Executive summary](docs/executive-summary.md), [Enterprise guide](docs/enterprise.md) |
| Point an AI assistant at it | [llms.txt](llms.txt), [AI overview](docs/ai-overview.md) |

## Contributing and security

Bug reports, ideas and pull requests are welcome: start with [CONTRIBUTING.md](CONTRIBUTING.md). Please report vulnerabilities privately, as described in [SECURITY.md](SECURITY.md).

## License

Copyright 2026 Alessio Bianchini. Licensed under the [Apache License 2.0](LICENSE). The licence covers the code, not the Twin name and logo: see the [brand guide](docs/brand/README.md#using-the-name-and-logo).

Twin is an independent project and is not affiliated with Anthropic, Google, Microsoft or Telegram.
