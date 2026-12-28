# ADR-0003: Importing memory from chats, mail and personal documents

**Status:** Accepted
**Date:** 2026-12-21
**Deciders:** Alessio Bianchini
**Updates:** [ADR-0002](0002-local-model-and-memory.md), decision 6 (memory) and the Security section

## Context

With the memory of M2 (ADR-0002) Twin learns only from what its user says while talking to it: `remember` and the asynchronous extraction from their messages. The user's past, however, lives elsewhere:

- **chats** with other assistants and other people (exports from Claude, ChatGPT, Telegram, WhatsApp);
- **mail** (Gmail and Microsoft, already reachable through the Productivity server);
- **personal documents** such as a bio, a CV, notes.

The user should be able to import it and have Twin derive facts about them and summaries of the past.

The problem is that **ADR-0002's security rule forbids it on purpose**: facts come only from the user's messages, never from tool results, so that a hostile email cannot write "my IBAN is..." into memory. Imported content is by definition written by others or at other times: it is untrusted. An import built on weak rules would become a permanent prompt-injection channel.

Constraints:

- **Imported text does not leave home.** An entire mailbox sent to a cloud model is worse than any wrong fact.
- **It also works on CPU only**, more slowly (ADR-0002): importing is a background job.
- **No silent writes.** The user decides what enters their memory.

## Decision

Decisions are numbered across ADRs, continuing from ADR-0002.

7. **An import is an explicit job the user starts, never implicit.** No continuous mailbox watcher, no "Twin has read your mail and now knows...". Every job (`ImportJob`) has a declared source, a scope (date range, label or folder, maximum number of items), a visible status, and can be cancelled.

8. **Sources are adapters that produce text items with provenance** (`SourceKind`, `SourceRef`, date, text). In phases:
   - **Phase 1, text:** text or Markdown files (a bio) and chat exports.
   - **Phase 2, mail:** through the read tools the Productivity server already has (Graph and Gmail), within the job's scope. No mbox parser.
   - **Later:** PDF and Word, when a parser is justified.

9. **Extraction runs only on the local model.** Import jobs are `LocalOnly` (ADR-0002, decision 1), even for text that seems harmless: imported material never goes to Claude. Without a local model the import is disabled and says so; there is no cloud fallback. The extractor has no tools: it is a pure generation call, so an instruction hidden in the text cannot make anything happen. Imported text is marked as data in the extractor's prompt, and the output is validated (schema, maximum length, maximum candidates per item).

10. **Extraction produces candidates, not facts.** Each result is a `MemoryCandidate`: the fact's text, its source, a short excerpt (at most 200 characters), confidence, and a status `Pending | Accepted | Rejected`. A candidate becomes a `MemoryFact` only when the user accepts it in a review queue that shows the source next to each candidate.

11. **Every fact carries its provenance:** source kind, reference and, for imports, the job. Automatic recall injects only facts from the user's own words and the imported ones they accepted. Everything else is found only with an explicit `search_memory`.

12. **Deduplicate before review.** A candidate too similar (cosine similarity above a model-dependent threshold) to an existing fact or to another candidate of the same job is not queued.

13. **The past is "generated" in two forms, with different rules.**
    - **Facts** about the user: through candidates and review (decision 10).
    - **Episodic summaries** of imported material: stored with their provenance, not injected automatically, available on search with the source labelled. The summary of a hostile text is a hostile text.

14. **Raw text is not kept.** After extraction only the candidates with their 200-character excerpt remain, and the excerpt is cleared once reviewed. Deleting a job deletes the facts and candidates born from it. Import tools write only identifiers and counts to the audit log, never text.

15. **The "untrusted content" flag is per conversation, not per turn.** Once external content has entered a conversation, `Write` tools ask for confirmation. An import job, being external by definition, can never save facts without the review queue, whatever the state of the conversation.

## Options considered

### Decision 7: when to import

| Option | Pros | Cons |
|---|---|---|
| **Explicit job with a scope (chosen)** | Control, predictable cost, no privacy surprises | Must be started by hand |
| Continuous watcher (new mail, new chats) | Memory always up to date | Permanent injection surface, continuous local-model cost, no moment for review |
| Let Claude read the mail and call `remember` | No new code | Exactly the scenario ADR-0002 forbids; the text leaves home |

### Decision 9: who extracts

| Option | Pros | Cons |
|---|---|---|
| **Local model only (chosen)** | Text stays home; zero cost per token | Lower quality; slow on CPU; needs the local model |
| Claude for `CloudAllowed` material, local for the rest | Better quality | Who decides what is `CloudAllowed` in a mailbox? A mistake is irreversible |
| Local with a fallback to Claude | Always works | Breaks the privacy guarantee exactly when the local model is missing |

### Decision 10: what enters memory

| Option | Pros | Cons |
|---|---|---|
| **Candidates + human review (chosen)** | No silent writes; the source is in plain sight | Costs attention: a large mailbox yields many candidates |
| Automatic acceptance above a confidence threshold | No effort | A well-written injection has high confidence |
| Automatic acceptance, `forget` later | Fast | The damage (a hostile fact injected into every turn) happens before anyone sees it |

## Trade-off analysis

- **Control vs. effort.** The review queue is the real cost of this ADR. Deduplication, a cap on candidates per item and grouping by source limit it, but a ten-year mailbox is still hours of work. Accepted: memory influences every future answer.
- **Privacy vs. quality.** A small local model extracts worse than Claude and gets language or context wrong. Accepted because every candidate passes through the user and quality is measured.
- **Narrow scope vs. completeness.** A job limited by date or label leaves part of the past out. It can be run again with a different scope, and deduplication avoids repeats.

## Consequences

**Easier:**
- Giving Twin the user's past without the text of mail and chats leaving home.
- Knowing where everything Twin believes comes from, and deleting a whole import.
- Reusing the same extractor with different input.

**Harder:**
- Review takes time and needs an interface.
- Importing needs a local model that really works: without one, the feature is not there.
- The memory schema grows (provenance, candidates, jobs).

**To revisit:**
- Accepting candidates automatically from sources the user wrote, with an explicit choice per source.
- Encryption of facts at rest: today they are clear text in Postgres.

## Security

- **All imported material is untrusted**, the user's own bio included: the file may have been edited or pasted from elsewhere.
- **The extractor has no tools and cannot see existing memory:** it can neither act nor read other facts, so an injection has no effect beyond the candidate it produces.
- **A hostile candidate stays a candidate:** until accepted it is not in memory and is not injected into any turn.
- **Mail access stays with the Productivity server** (accounts, encrypted tokens). Importing adds no credentials and writes nothing to the mailbox.
- **A job has a scope and a cap** on items and time.
- **Secrets in the text** (passwords, tokens, IBANs) are caught by a heuristic check before they become candidates.

## Implementation status

- [x] Prerequisites: per-conversation untrusted flag, provenance column and filtered recall, audit without fact text.
- [x] Reusable extractor: no tools, validated output, local only.
- [x] Import jobs and candidates, review queue (API, desktop UI, Telegram buttons), deduplication, deletion of a job.
- [x] Phase 1 sources: pasted text and Markdown; Claude, ChatGPT, Telegram and WhatsApp exports; public profile pages; PDF and Word as documents. Deviation from decision 7: job progress is kept in memory and an import does not resume after a restart.
- [x] Heuristic secret check; export of the memory.
- [x] Phase 2 source: sent mail through the Productivity server (`list_sent_emails`, read only, kept out of the agent's tools), with account, date range and a cap of 200 messages. Quotes, forwards and signatures are removed before extraction. Tested with fakes; not yet tried with a real mailbox. Deviation from decision 8 ("text items with provenance"): the source reference of a mail candidate is the job label, not a message id, because several messages share a piece of text.
- [ ] Episodic summaries of imported material (summaries of Twin's own conversations exist).
