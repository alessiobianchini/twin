# ADR-0002: Local model as a privacy router, and memory (M2)

**Status:** Accepted
**Date:** 2026-12-21
**Deciders:** Alessio Bianchini
**Updates:** [ADR-0001](0001-base-architecture.md), decisions D2 (agent loop) and D3 (memory and embeddings)
**Updated by:** [ADR-0003](0003-memory-import.md) (memory import)

## Context

ADR-0001 uses only Claude for reasoning and knowingly accepts that the content of conversations leaves home ("hybrid"). M2 brings personal memory and documents, and with them new background tasks:

- extracting facts about the user from conversations;
- summarising conversations and documents;
- computing embeddings for search.

These tasks are frequent, simple and often touch the most personal data. They are the natural candidates for a local model: no cost per token, and the data stays home.

Constraints on top of ADR-0001:

- **Three runtimes for the local model:** an Ollama managed by Twin, any OpenAI-compatible endpoint (LM Studio, llama.cpp, vLLM, an existing Ollama), and ONNX GenAI without external services.
- **GPU unknown:** everything must also work on CPU only, more slowly.
- **No local paths in the Brain** (ADR-0001, D4): model files cannot live in the Brain service.
- **Claude's specific features stay:** effort, prompt caching, fallback on refusals, reliable tool use.

## Decision

1. **The local model is a privacy router, not an alternative to Claude.** Claude remains the model of the agent loop with tools. The local model serves background tasks and steps in when Claude does not answer. Every task declares one of three data policies:

   | Policy | Tasks | If there is no local model |
   |---|---|---|
   | `CloudAllowed` | agent turn with tools | n/a (always Claude) |
   | `LocalPreferred` | fact extraction, conversation summaries | Claude, `effort: low` |
   | `LocalOnly` | summaries and chunking of documents marked private | the task stays queued and never goes to Claude |

   > *Update:* the implementation is stricter. Extraction and the summaries of finished conversations use the local model only and are simply off without one. The notes on the older part of a conversation that is still open follow the table: without a local model Claude writes them, because it already gets those messages at every turn. `Twin:Provider=Local` was added later: the local model then runs the whole loop, tools included, and Claude is never called.

2. **Chat fallback.** If Claude does not answer after the SDK's retries (5xx errors, timeouts, missing credentials) and there is a local model, Twin answers with it:
   - without tools;
   - with a note that the reply comes from the local model, without tools.

   Local models use tools far less reliably than Claude, and a wrong tool call can send an email.

3. **The agent loop stays on the Anthropic SDK. Microsoft.Extensions.AI serves only the local model and embeddings:** `IChatClient` for the former, `IEmbeddingGenerator<string, Embedding<float>>` for the latter. The reason in D2 still holds: a multi-provider abstraction would hide effort, caching and fallback.

4. **One protocol towards local models: OpenAI-compatible.** The Brain has one client (`Microsoft.Extensions.AI.OpenAI`) configured with `Twin:LocalModel:{Provider, Endpoint, Model, ApiKey}`. The three runtimes converge there:
   - **Ollama** (`Provider=Ollama`): an `ollama/ollama` container in the AppHost with a model volume and optional GPU; exposes `/v1`.
   - **External endpoint** (`Provider=OpenAICompatible`): just URL, model and an optional key (secret).
   - **ONNX GenAI** (`Provider=Onnx`): runs in the new `Twin.Inference` service, which exposes a subset of `/v1/chat/completions` (no streaming, no tools).
   - `Provider=None` (default): no local model; `LocalOnly` tasks stay queued.

5. **A new `Twin.Inference` service for ONNX models.** It hosts:
   - the **embeddings**, always (multilingual `bge-m3`, 1024 dimensions; `multilingual-e5-small`, 384 dimensions, for small machines);
   - the **generative ONNX model**, only with `Provider=Onnx`.

   This changes ADR-0001 D3: embeddings are no longer in-process in the Brain. The model files (~2 GB for `bge-m3`) live in one volume and the Brain stays stateless and path-free. The cost is one network hop per embedding, negligible next to inference.

6. **Memory (M2) with three levels in the same Postgres**, as in ADR-0001 D3:
   - **episodic:** one summary per conversation, with an embedding;
   - **semantic:** facts with text, embedding, source (conversation and message), date, confidence and soft delete;
   - **documentary:** chunks with embeddings.

   Details:
   - **Vectors:** a `vector` column without a fixed dimension and exact cosine search, no HNSW: at one person's scale the scan is fast, and changing model needs no migration. Every vector carries the name of the model that produced it, and only vectors of the same model are compared. An index is added if recall becomes slow.
   - **Recall on every turn:** before calling the model, the facts and summaries closest to the message go into a block of the user message, not into the system prompt, so the prompt cache stays valid.
   - **Tools:** `remember` (write) saves a fact; `search_memory` (read); `forget` (write) is a soft delete, recoverable for 30 days, then permanent.
   - **Asynchronous extraction:** after each turn, in an in-memory queue. A failure never blocks the chat.

## Options considered

### D7: Role of the local model

| Option | Pros | Cons |
|---|---|---|
| **Privacy router (chosen)** | Privacy and zero cost on frequent tasks; the loop with tools stays reliable | Two models to watch; extraction quality depends on the local model |
| Offline fallback only | Minimal work | No privacy or cost benefit while Claude works |
| Full alternative (tools included) | Maximum independence from the cloud | Abstracting the loop (against ADR-0001 D2); unreliable local tool use on actions with real effects |

### D8: Integrating the three runtimes

| Option | Pros | Cons |
|---|---|---|
| **One OpenAI-compatible client, ONNX behind `Twin.Inference` (chosen)** | One code path in the Brain; every runtime is a configuration change | `Twin.Inference` must implement part of the OpenAI API |
| One client per runtime (OllamaSharp, OpenAI, in-process ONNX GenAI) | Access to each one's specific features | Three paths to test; in-process ONNX brings model files into the Brain |
| Semantic Kernel / Agent Framework | Ready-made connectors | Same objection as ADR-0001 D2: one more layer between us and Claude |

### D9: Where embeddings run

| Option | Pros | Cons |
|---|---|---|
| **`Twin.Inference` (chosen)** | Light, path-free Brain; one place for ONNX models and the GPU | One more service and network call |
| In-process in the Brain (ADR-0001) | No network call | ~2 GB of model and a local path in the Brain, against D4 |
| Ollama's embeddings | No ONNX code of our own | Embeddings would work only with `Provider=Ollama`, while memory must always work |

## Trade-off analysis

- **Privacy vs. quality.** Extraction by a small local model is less precise than Claude's. Accepted, because facts can be corrected and deleted and quality is measured ([extraction eval](../eval-extraction.md)).
- **One choice per runtime vs. one protocol.** Converging on OpenAI-compatible gives up Ollama's specific features (such as pulling a model through its API). In exchange the Brain has one client and one set of tests.
- **One more service.** `Twin.Inference` adds a container to every topology but takes model files and the GPU dependency out of the Brain.

## Consequences

**Easier:**
- Trying a different local model: configuration, not code.
- Handling private documents without sending their text to Claude.
- Lowering the cost of background tasks.

**Harder:**
- There are two models to evaluate instead of one.
- `Twin.Inference` must be sized: RAM for `bge-m3` plus a generative model, and the GPU passed to the container.
- Changing the embedding model needs a full recompute.

**To revisit:**
- Read-only tools in the local fallback, with real data on local tool use.
- A "private conversation" command that keeps a whole turn local.
- GPU execution for ONNX (CUDA or DirectML).

## Security

- **Facts come only from the user's messages**, never from tool results. A malicious email cannot write "my IBAN is..." into memory. `remember` called after untrusted content needs confirmation, like every `write`. Untrusted content is tracked **per conversation, not per turn** (`Conversation.HasUntrustedContent`, which only ever goes up): an email read in one turn stays in the history the model rereads, so a plain "ok" in the next turn is not enough. Accepted cost: in a conversation that has read mail, every `write` asks.
- **Provenance of facts.** Every fact has a `Source`: `User` (its words match the user's message of that turn, at least 30% of them), `Confirmed` (the user confirmed saving it) or `Unverified`. Automatic recall reads only `User` and `Confirmed`; `search_memory`, which the user asks for on purpose, also shows `Unverified` ones, marked. The check is a heuristic, not proof: if the user pastes an email into a message, its text counts as theirs. The recall marker is neutralised inside fact text, so a fact cannot open a block of its own.
- **Where a fact's text lives, and for how long.** In `MemoryFacts`, in clear text: Postgres is the trust boundary. `forget` hides it, `restore_memory` brings it back for 30 days, then maintenance deletes it. The text must not linger elsewhere:
  - **`AuditLog`:** memory tools record only the id and outcome, never the text (the `fact` field is `[redacted]`).
  - **The model's call in `Messages`:** the `remember` call is stored with `fact` redacted. The same applies to `PendingAction.InputJson` once the action is resolved.
  - **Recall blocks in `Messages`:** they quote facts inside user messages. On final deletion, maintenance removes the fact's line from those messages first.
  - **What cannot be cleaned:** the message in which the user gave the information and the replies that repeat it stay in the conversation. Deleting that text means deleting the conversation.
- **Memory writes are limited per turn.** One write (`remember`, `forget`, `restore_memory`) per turn runs on its own; further ones ask. `forget` and `restore_memory` also ask for a fact that was not shown in that turn, so a poisoned fact cannot empty or rewrite memory unseen. Known limit: a steered model can call `search_memory` and then `forget` on one fact; it stays a single deletion, recoverable for 30 days.
- **Robustness.** Recall is best effort: a Postgres or embedding failure does not stop the turn. The embedding client has a short timeout (3 s), no retry and a circuit breaker. Every vector carries its model and length, and search never compares vectors of different lengths. Recomputing never deletes an existing vector if the service fails halfway. Turns of the same conversation are serialised (the Brain runs as a single instance). Tool inputs are validated before execution, and the error names the field.
- **The recalled block stays in the history.** It is stored with the message and replayed every turn: if a fact is corrected or forgotten, the old block remains visible to the model in that conversation until the 30-day purge. That is the price of not invalidating the prompt cache. The block is capped at `RecallMaxChars`.
- **`search_memory` is no looser than recall.** It uses `MinSimilarity` (or `SearchMinSimilarity` when set) and at most `RecallCount` results. With e5 a lower threshold returned the whole table (unrelated texts score 0.75 to 0.81).
- **Secrets.** `remember` asks for confirmation when the text looks like an IBAN, card number, password, API key or token (a heuristic: it warns, it does not guarantee). A saved secret is still clear text in Postgres and, if recalled, reaches the model: better not to save it.
- **Recalled facts enter the prompt as data**, in a marked block, not as instructions.
- **An external OpenAI-compatible endpoint** is treated as an external service: key in user-secrets or a vault; over Tailscale if it is on another machine.
- **The embedding endpoint receives every fact.** `Memory:EmbeddingEndpoint` is validated at start: absolute URI, http, https or service-discovery scheme; a host outside this machine needs `Memory:AllowRemoteEmbeddings=true`, otherwise the Brain does not start.
- **`Twin.Inference` has no public ports** and requires a key. With `Parameters:inference-api-key` the Brain uses that one instead of the channels' key, so the channels' key does not open Inference.

## Implementation status

- [x] `Twin.Inference` with ONNX embeddings, and `IEmbeddingGenerator` in the Brain.
- [x] Memory schema on pgvector; `remember` / `search_memory` / `forget`; recall on every turn.
- [x] Local model client, optional Ollama container, chat fallback without tools, and later `Twin:Provider=Local`.
- [x] Asynchronous fact extraction (opt-in, `Memory:ExtractFacts`) with a review queue, and episodic summaries of finished conversations.
- [x] Generative ONNX model in `Twin.Inference`: parsing and format are covered by tests; generation has not been tried with a real model.
- [x] Document memory. The per-document `Private` flag is not implemented: use `Twin:Provider=Local` to keep document text away from the cloud.
