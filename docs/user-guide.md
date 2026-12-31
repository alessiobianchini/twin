# Twin user guide

Twin is a personal assistant that works for one person: it chats, keeps a memory of what you tell it, can write like you and,
with accounts linked, reads your mail, calendar and tasks. This guide is for the person who uses it. To install and run it
see [deploy.md](deploy.md); when something breaks see [troubleshooting.md](troubleshooting.md).

## Getting in

Open the address of your Brain (locally `http://127.0.0.1:8080/`) and enter the access key from your `.env` (`TWIN_API_KEY`).
The browser swaps it for a token of its own, so the key does not stay on the device. Status > Devices lists the browsers that
are signed in; Revoke signs one out. The language picker (English, Italiano, Español, Français, Deutsch) is stored in the Brain; the Telegram bot follows it.

## The screens

| Screen | What it is for |
|---|---|
| **Chat** | Talk to Twin. Stop interrupts a reply. "Correct" on a draft teaches Twin how you would have said it. |
| **To review** | Facts Twin is not sure about (imports, extraction). Accept, edit or reject each; nothing is remembered before you accept. |
| **Memory** | Every saved fact: search, edit, forget (recoverable for 30 days), find duplicates. Below it, summaries of past conversations. |
| **Import** | Feed Twin your past: pasted text, a WhatsApp chat export, public profile links, the mail you sent (from a linked account, within the dates and the maximum you choose; quotes and signatures are removed). Everything goes through To review. |
| **Persona** | The lines that describe how you speak and decide (Voice, Judgment, Never, Examples), with versions you can restore. "Learn my style" proposes Voice lines from a chat export; the Twin test compares drafts with and without the persona. |
| **Status** | What is configured and whether each dependency answers (database, tools, embeddings, model), devices, reminders, documents and the autonomy rules. |

## Memory

- Say "remember that..." or state a lasting preference and Twin saves a **fact**. Before each message the closest facts are added to it.
- A fact that looks like a password, key, card number or IBAN is saved only after you confirm; better not to store such things.
- A fact Twin cannot tie to your own words is **unverified**: listed in search, never added to messages by itself.
- "Forget" hides a fact for 30 days (restorable), then it is deleted. A newer fact can **supersede** an older one: the old one moves to history.
- A fact that stops being true on a known day ("I am in Rome until Friday") can carry an end date: after it Twin no longer uses it, and the Memory screen says "expired". **History** on a fact shows the versions it replaced.
- **Export (.md)** on the Memory screen saves every fact, with its date, source and end date, as one Markdown file you can keep or give to another tool.
- Everything works from the keyboard (Tab, Enter, Esc closes the search), and a screen reader hears each reply when it is complete, and every confirmation Twin asks for.
- **Search** above the chat finds past conversations by the words you or Twin wrote (all of them in one message, in any order) and opens the one you choose.
- **Delete** above the chat removes the open conversation and its summary for good. Facts remembered from it stay: forget them on the Memory screen.
- To install Twin as an app, use the browser's install button on the address bar (Chrome and Edge); the app only caches its own pages, never your data.
- **Documents** (Status): add Markdown or text files and ask about them; answers cite `[document > section]`. Deleting a document removes it from recall.
  Two shortcuts: send a `.md`, `.txt`, `.docx` or `.pdf` file to the Telegram bot, or set `Documents:WatchFolder` (see the [reference](reference.md#documents)) and every `.md`, `.txt`, `.docx` or `.pdf` file you drop in that folder is added within a minute (a scanned PDF is added only if [OCR](reference.md#documents) is set up, otherwise it is reported).
- **Past conversations**: with a local model, finished conversations are summarised once so Twin can answer "what did we decide about...".

## Persona

The persona is a description, never an order: it cannot grant permissions or switch off confirmations. Lines marked local-only
never go to Claude. You see, edit, export and delete it on the Persona screen; every save makes a new version.

## What Twin does on its own, and what it asks first

| Kind of action | Examples | Behaviour |
|---|---|---|
| Read | listing events, searching memory, reading an email or a file attached to it | runs |
| Write | saving a fact, creating a reminder | runs, unless this conversation has read external content (email, web, documents): then it asks |
| Dangerous | sending or answering an email, creating, moving or deleting a calendar event, completing or changing a task | always asks: Confirm / Cancel in the chat or on Telegram |

Activity lists every tool Twin used, asked to use or was refused, with what came of it; you can show one tool, or only what failed.

In Status > Autonomy you can make a write action ask first every time, or only the first N times (type N next to the tool: once you
have confirmed it N times it runs on its own again). Rules only tighten, never relax. The digest lists what ran by itself in the
last 24 hours; a fact or a reminder Twin created on its own has an **Undo** button (the fact is forgotten and can be restored for
30 days, the reminder is cancelled). A message to another person is always a draft for you to send.

## Telegram

Send your bot a message from a chat listed in `Telegram:AllowedChatIds` (others are ignored). `/new` (`/nuova`) starts a new
conversation, `/brief` prepares the daily brief, `/reminders` (`/promemoria`) lists your next reminders with a cancel button, `/documents` (`/documenti`) your documents with a delete button, `/status` (`/stato`) which parts work, `/language en|it|es|fr|de` (`/lingua`) the language (shared with the desktop app), `/memories` (`/ricordi`) shows facts to review; Confirm/Cancel and
Remember/Discard are buttons. The conversation survives a restart. Reminders arrive as messages and are re-sent if Telegram was down.
With a local model the reply appears as it is written. If something stops working (model, embeddings, a tool, the sign-in of a Google account, or the Brain itself) for
two minutes in a row the bot tells you once, and again when it is back. A `.md`, `.txt`, `.docx` or `.pdf` file you send becomes a document. Send a photo or a screenshot, with a question as its caption if you like, and Twin tells you what it says.

## Voice messages

In the desktop app press the microphone, speak, press it again: the words land in the message box, so you can correct them before you send.

Or speak to the bot: it writes down what it heard after 🎤, so a mistake is visible, then answers. Up to 5 minutes. A voice message you forward is only written down. It must be [set up first](reference.md#voice-messages).

## Pictures

In the desktop app use the picture button next to the message box, or paste a screenshot, then ask: "when is this due?", "what does this error mean?". You can go on asking about the same picture for an hour.
After that Twin has forgotten it and asks for it again. The model you use must be able to see images; if it cannot, Twin says so.

## Web search

When it is [set up](reference.md#web-search), ask about something current: "what time does the museum close on Sunday?", "is there news about...?". Twin gives the address of the pages it used: open them when the answer matters. It reads the extracts of the search engines and, when they are not enough, the page itself. You can also write an address and ask about it: "summarise https://...".

## Reminders

Ask in plain words ("remind me tomorrow at 9 to call the dentist", "every Monday..."). Status lists the upcoming ones with Cancel;
cancelling a repeating one stops the whole series. They appear as a desktop notification and on Telegram, where **+10 min** and **+1 h** buttons under the message remind you again later.

## Privacy: what leaves the machine

- **To Claude** (only when configured): your messages, the recalled facts and persona lines marked for the cloud, and tool results.
  Pictures too. With `Twin:Provider=Local` nothing goes to Claude.
- **Voice messages** are written down on the machine where Twin runs. The audio goes to no other service than Telegram, which carries what you send to the bot, and is not saved; the text is.
- **Web search** (only when set up): the words Twin searches go to public search engines, and the sites of the pages it opens see your internet address. It is told to leave private details out; you can check every search and page in Activity.
- **Pictures** are never saved: the last one of a conversation stays in memory for an hour.
- **Never to the cloud**: fact extraction, imports, conversation summaries and the Twin test run on the local model only.
- **Embeddings** go to `Memory:EmbeddingEndpoint`; the Brain refuses to start if it is not on this machine unless you allow it.
- **Stored in Postgres, unencrypted**: facts, documents, summaries, persona, conversations, audit log. The linked mail accounts' tokens are encrypted.
  Protect the disk and the backups. API keys are never in the database.
- **Delete everything**: `powershell -File scripts/down.ps1 -RemoveData` removes the database volume (memory, persona, conversations); delete `backups/` and `.env` too.
  To remove one thing: forget a fact, delete a document or conversation summary, delete the persona (Persona screen).
