# Roadmap

Where Twin is and what comes next. Work is tracked as [issues](https://github.com/alessiobianchini/twin/issues); this page gives the order and the reasons. There are no dates: this is a personal project.

## The goal

1. **It starts with one command and survives restarts**: data, conversations, schedules.
2. **It answers fast enough to use** and shows progress while it works.
3. **It is safe by default**: sessions can be revoked, actions are confirmed, memory is visible and editable, backups restore.
4. **It learns what the user wants it to learn**, with review, provenance and deletion.
5. **It reaches the real world**, verified there and not only against fakes.
6. **Someone else can install and upgrade it** from versioned images and a guide.

## Working today

- **Core:** agent loop on Claude or a local model, tool policy with confirmations, audit log, streaming replies (local model), status and health alerts.
- **Memory:** facts with provenance, expiry and history; review queue; duplicates; past conversations; documents (Markdown, text, Word, PDF).
- **Import:** pasted text, chat exports (Claude, ChatGPT, Telegram, WhatsApp), public profile pages, sent mail (Gmail and Microsoft, scope and caps; tested with fakes only).
- **Persona:** versioned profile, interview, style learned from a chat, corrections, Twin test.
- **Autonomy:** per-tool rules, daily digest, undo.
- **Channels:** installable desktop web app in five languages, Telegram bot, command line.
- **Operations:** Docker Compose, backup and restore, key rotation, per-device sessions, release pipeline.

## Next: verify it in the real world

These parts are built and covered by automated tests, but not yet proven with real accounts and devices:

- Microsoft 365 and Google (mail, calendar, tasks), end to end
- The Telegram bot with a real token, including confirmations, reminders and the morning brief
- Remote access over Tailscale, following the [deploy guide](deploy.md#remote-access-with-tailscale)
- Installing the desktop app as a PWA in Chrome and Edge
- Importing a profile page built with JavaScript, with the optional browser image
- Importing sent mail from a real Gmail and a real Microsoft mailbox

**1.0 means** these are done and a second person has installed Twin from the docs alone.

## Then

- Streaming replies with Claude (they stream with a local model today)
- Text recognition (OCR) for scanned PDFs
- Persona suggestions in the user's language: the lines learned from a chat are written in Italian today

## Later

- Voice: wake word, speech to text and text to speech
- PC control and home automation through MCP servers
- Long-running background jobs, and a dashboard for cost and latency

## Not planned

Multi-tenant hosting, SSO and team features: Twin is one person's assistant, by design.
