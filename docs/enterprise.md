# Twin for enterprise evaluation

This page states what Twin does today for security, data governance and operations, and where it does not yet meet enterprise expectations.
Everything here is taken from the code and the other documents; where something is not done, it says so.

## 1. Deployment models

| Model | How | Notes |
|---|---|---|
| Workstation | `scripts/up.ps1` (Aspire AppHost, Postgres in a container) | Fastest; data on the user's disk |
| Server / home lab | `docker compose` with images by tag (`TWIN_VERSION`) | [deploy guide](deploy.md) |
| Remote access | Tailscale `serve`, or a TLS reverse proxy | Never publish the port as plain HTTP; never use `funnel` |
| Air-gapped | Local chat model (vLLM, Ollama, ONNX) and local embeddings | `Twin:Provider=Local`; no external call needed |

Requirements: .NET 11 runtime (or the container image), Postgres with pgvector, an OpenAI-compatible endpoint for a local model *or* Claude credentials.

## 2. Architecture in one paragraph

One **Brain** service holds the agent loop, memory, persona, tool policy and audit log. Channels (desktop UI, Telegram, CLI) and tools (the MCP
Productivity server for mail, calendar and tasks) are thin services around it. State is in Postgres. Diagram and ADRs: [architecture](architecture.md).

## 3. Security controls in place

| Area | Control |
|---|---|
| Authentication | Shared key (`X-Twin-Key`), per-browser device tokens (only a hash is stored), separate service key for the Telegram bot |
| Brute force | Ten wrong keys per minute lock the address out for 1 to 15 minutes; keys tried are never logged |
| Key rotation | Overlap window with `Twin__PreviousApiKey`, so clients do not lose access |
| Token storage | Linked mail accounts encrypted with `TOKEN_ENCRYPTION_KEY` |
| Network | Brain bound to `127.0.0.1`; Postgres, Productivity and Inference reachable only on the compose network |
| Tool risk | Each tool is Read, Write or Dangerous. Read runs; Write runs unless untrusted content was read in the conversation; Dangerous always asks |
| Prompt injection | After email or web content enters a conversation, every write asks for confirmation; autonomy rules cannot be changed by a tool |
| Autonomy limits | Per-tool "ask first" or "ask the first N times"; rules only add questions |
| Audit | Every tool call is recorded with decision and outcome; fact text is not copied into the audit log |
| Secrets in memory | Extraction refuses passwords, IBANs, PINs; measured in the [eval](eval-extraction.md) |
| Remote embeddings | The Brain refuses to start if embeddings point off the machine unless `Memory:AllowRemoteEmbeddings` is set |
| Supply chain | CI builds with warnings as errors and fails on a package with a known vulnerability, Dependabot enabled, images built in the release pipeline |

## 4. Data governance

- **Where:** Postgres volume `twin-postgres`. Fact text, documents and messages are stored **unencrypted**; use disk or volume encryption.
- **What is sent out:** to the chat model (Claude, unless the provider is local) the conversation and the recalled facts; to the embedding endpoint
  every fact and document chunk (local by default); to public search engines the words of a web search, and to a website the request for a page (both off by default). Nothing else leaves the machine.
- **Retention:** forgotten facts are recoverable for 30 days, then deleted together with their lines in stored recall blocks; replaced fact versions are
  purged after a while; facts can carry an expiry date.
- **Subject rights:** the memory screen lists, edits, expires and forgets every fact; documents can be deleted; the memory can be exported as one Markdown file (`GET /api/memory/export`); the full database can be backed up and restored.
- **Provenance:** each fact records its source (chat, import, profile link, document).

## 5. Operations

- **Health:** `/alive`, `/health`, and a Status screen listing Postgres, tools, embeddings and model. The Telegram bot sends an alert when a dependency stays down.
- **Observability:** logs via `docker compose logs`; traces and metrics via OpenTelemetry (`OTEL_EXPORTER_OTLP_ENDPOINT`).
- **Backup and restore:** `scripts/backup.ps1`, `scripts/restore.ps1`; the restore is covered by an automated test.
- **Upgrades:** pull by tag, migrations are applied at start. Update steps are in the [deploy guide](deploy.md).
- **Releases:** tagged builds publish container images through the release pipeline.
- **Quality gate:** more than 800 automated tests across Brain, Telegram, Inference and Productivity; every change goes through CI (build and tests, browser tests, compose smoke test).

## 6. Compliance posture

Twin has **no certifications and no external audit**. It can support a compliance programme because data is under the operator's control and
actions are audited, but the following are the operator's responsibility:

- encryption at rest and in transit (TLS in front, disk encryption)
- access control beyond the shared key (there is no SSO, SCIM or role model)
- data processing agreements with the model vendor if Claude is used
- retention policy beyond the defaults above

## 7. Known gaps for enterprise use

| Gap | Status |
|---|---|
| Multi-user and multi-tenant | Not supported: one user per instance |
| SSO / SAML / OIDC, RBAC | Not available |
| Encryption of data at rest in the application | Not available (use disk encryption) |
| Scanned PDFs (OCR) | Optional, off by default: local Tesseract, no JBIG2 (see the [reference](reference.md#documents)) |
| High availability | Single Brain instance by design |
| External penetration test | Not done |

## 8. Evaluation checklist

1. Run it on one workstation with a local model: [quick start](../README.md#quick-start).
2. Work through the [production checklist](deploy.md#production-checklist).
3. Review one week of the autonomy digest and the audit log.
4. Run the extraction eval on your model: [eval guide](eval-extraction.md).
5. Decide which of the gaps above block your use case.
