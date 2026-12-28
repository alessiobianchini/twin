# ADR-0001: Base architecture

**Status:** Accepted
**Date:** 2026-12-21
**Deciders:** Alessio Bianchini
**Updated by:** [ADR-0002](0002-local-model-and-memory.md) (D2 and D3: local model, embeddings in `Twin.Inference`)

## Context

Twin is a personal assistant with four ways to interact (voice with a wake word, Telegram/web chat, a desktop tray app, a CLI) and four areas of capability planned from the start: productivity (email, calendar, tasks), control of the PC and the home, personal memory, and help with software development.

Constraints and forces:

- **Stack:** .NET + Aspire, the platform we know best.
- **Hybrid:** reasoning uses Claude through its API; data, memory and services stay under our control.
- **Three deployment topologies:** standalone (one PC), homelab and cloud, connected with Tailscale. The same build must run in all three.
- **Two productivity suites:** Microsoft 365 and Google Workspace, possibly with several accounts each.
- **Voice:** perceived latency under 2 s to the first word. The hardware for local speech-to-text is not known yet.
- **Security:** Twin can send email, touch files, open locks. A mistake or a prompt injection (for example a malicious email) has real consequences.
- **Personal project:** one person builds and maintains it, so operational complexity must stay low.

## Decision

1. **One central Brain, thin channels, capabilities as MCP servers.** An ASP.NET Core service (`Twin.Brain`) owns the conversation, context, policy and agent loop. Channels only authenticate the user, transform input and output (text, audio) and forward to the Brain over streaming HTTP. Each capability is an MCP server (C# SDK, `ModelContextProtocol`) that the Brain consumes as a client.
2. **An agent loop of our own on the Claude Messages API** (official C# SDK) for synchronous interactions. Long autonomous jobs ("fix this PR", research) are delegated to **Claude Managed Agents** or headless Claude Code, behind an `IBackgroundAgent` interface.
3. **Model:** `claude-opus-5-5` by default. `effort` is chosen per kind of request (`low` for voice and chat, `medium` for productivity, `high` for development and complex tasks). Prompt caching on system prompt + tools; server-side fallback on refusals.
4. **Memory on PostgreSQL + pgvector**, with embeddings computed **in-process through ONNX** (a multilingual model such as bge-m3).
5. **Topology-independent deployment:** Aspire AppHost for development; containers for the homelab (Docker Compose) and the cloud (Azure Container Apps + Azure Database for PostgreSQL). **Tailscale** is the only network between nodes; no public ports.
6. **Multi-suite productivity:** a single MCP server, `Twin.Mcp.Productivity`, with interchangeable providers (Microsoft Graph, Google APIs) and multi-account support.
7. **Voice behind interfaces** (`ISpeechToText`, `ITextToSpeech`, `IWakeWordDetector`). Start with Azure Speech for STT and TTS; add local Whisper.net once the hardware is known (M3).
8. **Security by design:** every tool has a risk level (`read` / `write` / `dangerous`); a policy engine in the Brain decides whether to run, ask for confirmation or refuse. Every tool call is recorded in an audit log.

## Options considered

### D1: Shape of the system

#### Option A: Monolith with in-process tools

| Dimension | Assessment |
|-----------|------------|
| Complexity | Low |
| Cost | Minimal |
| Scalability | Enough for one user |
| Team familiarity | High |

**Pros:** a single deployment, simple debugging.
**Cons:** PC control must run on the PC, so the monolith is tied to one machine; the tools cannot be reused by other clients (Claude Code, Claude Desktop); every new capability means redeploying everything.

#### Option B: Microservices with a message bus (RabbitMQ, Kafka)

| Dimension | Assessment |
|-----------|------------|
| Complexity | High |
| Cost | Extra infrastructure to operate |
| Scalability | High, but not needed |
| Team familiarity | Medium |

**Pros:** strong decoupling, native asynchronous events.
**Cons:** operational complexity out of proportion for one user; a home-made tool protocol instead of a standard.

#### Option C: Brain + MCP servers (chosen)

| Dimension | Assessment |
|-----------|------------|
| Complexity | Medium |
| Cost | Low |
| Scalability | Enough; each MCP server moves to where it is needed |
| Team familiarity | Medium (MCP is new, the C# SDK is official) |

**Pros:** open standard; MCP servers run where they must (the PC agent on the PC, the rest anywhere); reusable from Claude Code and Claude Desktop; existing ecosystem (Home Assistant and GitHub have official MCP servers).
**Cons:** more processes to start (Aspire absorbs this in development); network latency between the Brain and remote tools.

### D2: Agent loop

#### Option A: Our own loop on the Messages API (chosen for interactive use)

**Pros:** full control of latency (decisive for voice); human confirmation before risky actions inside the loop; local tools reachable over Tailscale without exposing them; no dependency on a beta.
**Cons:** loop, retries, context management and compaction are ours to maintain.

#### Option B: Claude Managed Agents for everything

**Pros:** Anthropic hosts the loop and the sandbox; no harness to maintain; long and scheduled sessions are native.
**Cons:** in beta; session runtime is billed on top of tokens; the history stays on the service until deleted; local tools must be exposed as custom tools with an extra round trip. We use it for **background jobs**, where these limits matter little.

#### Option C: Multi-provider framework (Microsoft Agent Framework, Semantic Kernel)

**Pros:** abstraction over the LLM provider, .NET integration.
**Cons:** one more layer between us and Claude's specific features (effort, caching, fallback, compaction); "switching provider" is not a requirement here.

### D3: Memory and embeddings

| Option | Pros | Cons |
|---|---|---|
| **Postgres + pgvector + in-process ONNX (chosen)** | One database for everything; free embeddings; data stays home; runs the same in every topology (CPU) | Slightly lower quality than the best API models; the model (~2 GB) ships with the Brain |
| Postgres + Voyage AI | High quality, nothing to operate | Cost per token; the text of personal documents leaves home |
| Ollama for embeddings | Easy to change model | One more service in every topology, with no advantage over in-process for a single model |
| Dedicated vector DB (Qdrant) | Advanced search features | A second datastore, double backups; not needed at our volumes |

Three levels of memory in the same schema: **episodic** (conversations and summaries), **semantic** (facts about the user with source, date and confidence, editable and deletable) and **documentary** (chunks for RAG).

### D4: Deployment topologies

| Profile | Brain + Postgres | Channels | PC agent |
|---|---|---|---|
| **Standalone** | On the PC (Aspire AppHost or Docker Compose) | On the PC | On the PC |
| **Homelab** | Mini PC/NAS, Docker Compose | Telegram and web on the server; tray and voice on the PC | On the PC, reached over Tailscale |
| **Cloud** | Azure Container Apps + Azure Database for PostgreSQL (pgvector) | As homelab | On the PC, reached over Tailscale (sidecar in the container) |

Rules that let one build run everywhere:

- Configuration only from environment variables / Aspire parameters; no local paths in the Brain.
- State only in Postgres; the Brain is stateless and can restart at any time.
- Telegram in **long polling**, not webhooks: no inbound port needed.
- The web app is reachable only from the tailnet.

### D5: Multi-suite productivity

| Option | Pros | Cons |
|---|---|---|
| **One MCP server, interchangeable providers (chosen)** | The model sees a single set of tools (`list_events`, `send_email`, ...) with an `account` parameter; a unified agenda is easy | The common model must cover the lowest common denominator of Graph and Google |
| Two separate MCP servers | Each exposes every native feature | Duplicate tools, the model must pick the suite; "what do I have tomorrow?" needs two calls and a merge |
| Third-party MCP servers | No code | Quality and security to verify; OAuth tokens entrusted to external code |

### D6: Voice

Only the interface is decided now; the local implementation comes in M3, when the hardware is known.

- **Wake word:** openWakeWord (ONNX, local): free and customisable.
- **End of utterance:** Silero VAD (ONNX).
- **STT:** Azure Speech at first; local Whisper.net if there is an NVIDIA GPU.
- **TTS:** Azure Neural TTS, synthesised sentence by sentence while the text streams in; Piper as a local alternative.

## Trade-off analysis

- **Control vs. maintenance.** Writing the agent loop takes more code than Managed Agents, but voice and confirmations are the heart of the experience and need control. The compromise: our loop for interactive use, a managed service for long jobs, behind an interface that lets us change our mind.
- **Privacy vs. quality.** Local embeddings and Postgres at home keep personal data under control; reasoning still uses Claude through its API, so the content of conversations leaves. This is the "hybrid" compromise, chosen knowingly.
- **Portability vs. simplicity.** Supporting three topologies demands discipline (stateless, config from the environment, Tailscale only) but adds no components: it is the same set of containers.
- **One model vs. model routing.** Starting from one model with `effort` per route avoids the complexity of a cascade and keeps a single cache namespace. To be reviewed with real cost and latency data (M5).

## Consequences

**Easier:**
- Adding a capability: a new MCP server registered in the AppHost.
- Moving Twin between PC, homelab and cloud without changing code.
- Reusing Twin's tools from Claude Code or Claude Desktop.

**Harder:**
- Distributed debugging: tracing (OpenTelemetry through ServiceDefaults) and an audit log are needed from the first milestone.
- OAuth for several Microsoft and Google accounts (token refresh, consent, encrypted storage).
- The PC agent depends on the PC being reachable: when it is off its tools disappear, and the Brain must say so.

**To revisit:**
- Local vs. cloud STT once the hardware is known (M3).
- A cheaper model for memory extraction and routing, with real cost data (M5).
- Official Microsoft/Google MCP servers in place of our own providers.

## Security

| Level | Examples | Behaviour |
|---|---|---|
| `read` | read the calendar, search memory | Runs automatically |
| `write` | create a task, draft an email, turn on lights | Automatic from authenticated channels, always in the audit log |
| `dangerous` | send an email, delete files, locks, PowerShell | Explicit confirmation on the originating channel, with a summary of the action |

- Tool results that carry external content (email, web pages, documents) are marked untrusted: a `dangerous` action cannot start in a turn without an explicit message from the user.
- Authentication per channel: Telegram only for allow-listed chat ids; web and CLI with keys and device tokens.
- Secrets in `dotnet user-secrets` in development and in the environment or a vault elsewhere; OAuth tokens encrypted at rest in the database.
- The PC agent exposes only a closed list of operations; PowerShell commands go through an allowlist.

## Implementation status

- [x] **M0:** solution, Postgres with pgvector, agent loop, policy engine, stored conversations, audit log. Deployment uses a hand-written `docker-compose.yml`; publishing to Azure Container Apps was not done.
- [x] **M1:** Telegram channel, `Twin.Mcp.Productivity` with Microsoft Graph and Google providers, morning brief with Quartz.NET. Not yet verified end to end with real accounts.
- [x] **M2:** local model and memory, detailed in [ADR-0002](0002-local-model-and-memory.md).
- [ ] **M3:** desktop tray app, voice pipeline, PC agent. (A browser-based desktop UI, installable as a PWA, exists.)
- [ ] **M4:** Home Assistant and GitHub MCP servers, `IBackgroundAgent`, proactive watchers.
- [ ] **M5:** answer evals, cost and latency dashboard, review of the model choice.
