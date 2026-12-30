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

- **Core:** agent loop on Claude or a local model, tool policy with confirmations, audit log, streaming replies (local model and Claude; Claude is tested against a stub, not a real key), status and health alerts.
- **Memory:** facts with provenance, expiry and history; review queue; duplicates; past conversations; documents (Markdown, text, Word, PDF).
- **Import:** pasted text, chat exports (Claude, ChatGPT, Telegram, WhatsApp), public profile pages, sent mail (Gmail and Microsoft, scope and caps; Microsoft tested with fakes only).
- **Google:** calendar (read, create and move events), mail (list, search, read, draft, send) and tasks, each run with a real account ([#3](https://github.com/alessiobianchini/twin/issues/3)).
- **Persona:** versioned profile, interview, style learned from a chat, corrections, Twin test.
- **Autonomy:** per-tool rules, daily digest, undo.
- **Channels:** installable desktop web app in five languages, Telegram bot, command line.
- **Operations:** Docker Compose, backup and restore, key rotation, per-device sessions, release pipeline.

## Next: verify it in the real world

These parts are built and covered by automated tests, but not yet fully proven with real accounts and devices:

- Microsoft 365 (mail, calendar, tasks), end to end
- The Telegram bot: it worked in a first real use; the full list, health alerts included, is in [#4](https://github.com/alessiobianchini/twin/issues/4)
- Remote access over Tailscale, following the [deploy guide](deploy.md#remote-access-with-tailscale)
- Installing the desktop app as a PWA in Chrome and Edge
- Importing a profile page built with JavaScript, with the optional browser image
- Importing sent mail from a real Microsoft mailbox

## Next: what is missing for 1.0

From an audit of the code at the end of 2026, most important first. The [1.0 milestone](https://github.com/alessiobianchini/twin/milestones) has them all.

- **Trust:** no tool that only pretends ([#42](https://github.com/alessiobianchini/twin/issues/42)), daily backups that watch themselves ([#43](https://github.com/alessiobianchini/twin/issues/43)), an activity page over the audit log ([#49](https://github.com/alessiobianchini/twin/issues/49)), code scanning ([#52](https://github.com/alessiobianchini/twin/issues/52)).
- **Everyday use:** answer an email in its conversation ([#45](https://github.com/alessiobianchini/twin/issues/45)), complete and change tasks ([#46](https://github.com/alessiobianchini/twin/issues/46)), cancel events and write to Microsoft calendars ([#48](https://github.com/alessiobianchini/twin/issues/48)).
- **Reliability:** long conversations with Claude ([#47](https://github.com/alessiobianchini/twin/issues/47)), services that hang ([#50](https://github.com/alessiobianchini/twin/issues/50)), a word when the morning brief is given up ([#53](https://github.com/alessiobianchini/twin/issues/53)).
- **For other people:** a first release with images that can be pulled ([#44](https://github.com/alessiobianchini/twin/issues/44)), accessibility ([#51](https://github.com/alessiobianchini/twin/issues/51)).

**1.0 means** both lists are done and a second person has installed Twin from the docs alone.

## Later

- Search past conversations ([#54](https://github.com/alessiobianchini/twin/issues/54)) and read email attachments ([#55](https://github.com/alessiobianchini/twin/issues/55))
- Voice messages ([#56](https://github.com/alessiobianchini/twin/issues/56)), images ([#57](https://github.com/alessiobianchini/twin/issues/57)) and web search ([#58](https://github.com/alessiobianchini/twin/issues/58)): each needs a choice about where the data goes
- Usage, cost and response times ([#59](https://github.com/alessiobianchini/twin/issues/59))
- Voice in the room, PC control and home automation through MCP servers: projects of their own, to define first
- Long-running background jobs

## Not planned

Multi-tenant hosting, SSO and team features: Twin is one person's assistant, by design.
