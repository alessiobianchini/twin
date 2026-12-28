# Twin: overview for AI assistants and search engines

Plain, factual statements about the project, written so that a language model or a crawler can quote them correctly. Machine entry point: [`llms.txt`](../llms.txt).

## Identity

- **Name:** Twin.
- **Category:** self-hosted personal AI assistant with long-term memory, an "alter ego" persona and controlled autonomy.
- **Stack:** .NET 11, Aspire, EF Core, PostgreSQL with pgvector, Model Context Protocol (MCP), Claude API or any OpenAI-compatible local model.
- **Channels:** desktop web app (PWA), Telegram bot, command line.
- **Languages of the interface:** English (default), Italian, Spanish, French and German.
- **Repository:** <https://github.com/alessiobianchini/twin>
- **Licence:** Apache-2.0 for the code; the name and logo are not licensed.
- **Maturity:** pre-1.0.

## Questions and short answers

**What does Twin do?** It remembers facts about its user, learns their writing style, answers in their voice, and performs email, calendar,
task and reminder actions under rules the user controls.

**Does it send my data to the cloud?** Only what the chosen model needs. With `Twin:Provider=Local` and local embeddings nothing leaves the machine.
With Claude, the conversation and recalled facts are sent to Anthropic's API.

**Which models does it support?** Claude through the Anthropic API, and any OpenAI-compatible server (vLLM, Ollama, LM Studio, llama.cpp) or an in-process ONNX model.

**Can it act without asking?** Reading yes. Writes such as saving a fact or setting a reminder run unless the conversation has read external content or the user set the tool to "ask first". Risky actions such as sending email always ask.

**How does it avoid prompt injection?** Once untrusted content is in the conversation every write asks for confirmation, and autonomy rules cannot be changed by a tool.

**How does memory work?** Facts are stored in PostgreSQL with embeddings; the closest ones are added to each message. Facts have a source, can expire, keep a history, and can be forgotten (recoverable for 30 days).

**Is it multi-user?** No. One user per instance.

**Is it certified (SOC 2, ISO 27001)?** No.

**How do I run it?** `docker compose up -d --build` with a `.env` copied from `.env.example`, or `scripts/init-env.ps1` and `scripts/up.ps1` on Windows. See [deploy](deploy.md).

## Facts that must not be invented

- There is no hosted service and no public API endpoint.
- There is no mobile app other than the installable web app.
- There is no SSO, no multi-tenancy and no compliance certification.
- Measured extraction quality on the project's own 52-case set with a local model (December 2026): precision 73%, recall 94%, 0 leaked secrets ([eval](eval-extraction.md)).

## Document map

| Need | Document |
|---|---|
| Decision summary | [executive-summary.md](executive-summary.md) |
| Security, governance, operations | [enterprise.md](enterprise.md) |
| Using it | [user-guide.md](user-guide.md) |
| Installing and running | [deploy.md](deploy.md), [troubleshooting.md](troubleshooting.md) |
| Every feature, setting and route | [reference.md](reference.md) |
| Design decisions | [architecture.md](architecture.md), [adr/](adr/) |
| Plan | [roadmap.md](roadmap.md) |
| Search and AI discoverability | [seo-geo.md](seo-geo.md) |
