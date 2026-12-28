# Twin: executive summary

*For decision makers. No code required. Technical detail: [architecture](architecture.md), [enterprise guide](enterprise.md).*

## What it is

Twin is a personal AI assistant that works as the user's **alter ego**: it remembers what the user tells it, learns how the user writes and decides,
and acts on their behalf (email, calendar, tasks, reminders) within limits the user sets. It is reachable from a desktop app, Telegram and a
command line, and all of them share one memory.

## The problem it solves

Generic AI chat tools forget everything between conversations, do not know the user's context, and cannot act. People repeat themselves, copy facts
between tools and still do the follow-up work by hand. Twin keeps a durable, reviewable memory and can do the routine work.

## What makes it different

| | Typical AI chat | Twin |
|---|---|---|
| Memory | Per conversation, opaque | Durable facts, each with its source, editable, expirable, with history |
| Where data lives | The vendor's cloud | Your own database, on your own machine or server |
| Model | One vendor | Claude, or a local model (vLLM, Ollama) when privacy or cost require it |
| Actions | Few, uncontrolled | Reading is free; risky actions always ask; every write is audited and most can be undone |
| Style | Generic | A persona learned from the user's own messages, scored by a self-test |
| Cost of ownership | Per seat, per token | Open source (Apache-2.0), run by you; local models cost no tokens |

## Business value

- **Time:** routine messages, reminders and morning briefs are handled without prompting.
- **Consistency:** the same context and tone in every channel.
- **Control:** data stays in the organisation's infrastructure; the user decides what the assistant may do alone.
- **Optionality:** switching between a cloud model and a local one is a configuration change, not a migration.

## Risk and control

- Autonomy is opt-out per action: any write can be set to "ask me first", and the rules can only add questions, never remove them.
- Content read from email or the web cannot silently trigger writes: once untrusted content has been read, every write in that conversation asks first.
- Secrets (passwords, IBANs, PINs) are not stored as memory; the extraction quality is measured on a fixed test set (0 leaked secrets in the latest run).
- An audit log records every action with its outcome; the daily digest lists what Twin did on its own, with an **Undo** button.
- Backup and restore are scripted and the restore is tested in the project's own test suite.

## Maturity: what to know before deciding

- Designed for **one user per instance**. There is no multi-tenant mode, no SSO and no role model yet.
- No third-party security audit and no compliance certification (SOC 2, ISO 27001) exist. See the [enterprise guide](enterprise.md) for what is
  and is not covered.
- Several integrations (Telegram, Microsoft/Google accounts, the browser UI) are covered by automated tests but have not all been exercised end to end with
  production credentials. The roadmap marks each of them.
- Local models answer more slowly and less accurately than the largest cloud models; the product is built to fall back to them, not to hide the difference.

## Where it is going

The [roadmap](roadmap.md) lists open work: verification with real accounts, reading scanned PDFs, importing the past from mail, and voice. The vision is recorded in [ADR-0004](adr/0004-persona-profile.md).

## Suggested next step

Run a two-week pilot with one user on a machine of their own, using a local model if the data is sensitive, and review the weekly
"what Twin did on its own" digest. Success criteria: hours saved per week, number of Undo clicks, number of corrected facts.
