# ADR-0004: Twin as an alter ego: the persona profile

**Status:** Accepted
**Date:** 2026-12-21
**Deciders:** Alessio Bianchini
**Updates:** [ADR-0001](0001-base-architecture.md) (product identity), [ADR-0002](0002-local-model-and-memory.md) (data policies), [ADR-0003](0003-memory-import.md) (import sources feed the profile)

## Context

So far the assistant knows **things about its user** (memory, ADR-0002 and 0003) but answers like any assistant. The goal is more: an **alter ego** that thinks and behaves like its user, writes in their voice, chooses as they would, and says so when something is not like them.

Three different things, best kept apart:

- **Memory:** facts about the user ("my dentist is Dr Rossi"). It exists.
- **Voice:** how they write and speak (tone, length, vocabulary, greetings, per channel and per recipient).
- **Judgment:** how they decide (values, priorities, what they would never do, when they ask before acting).

The main risk is not technical:

- **Impersonation.** An assistant that writes "like me" to third parties can make a colleague believe I wrote it. An error of judgment, unlike an error of style, has real effects.
- **Flattery.** An alter ego that only agrees does not think like its user, who can also say "no, I will not do that".
- **Data.** Voice is learned from mail and chats, which also contain other people's words. The raw material must not leave home (ADR-0003).

Constraints:

- No guaranteed GPU, so **no model training**; it must work on CPU (ADR-0002).
- One user: the profile describes them and nobody else.
- The user controls the profile: sees it, corrects it, deletes it.

## Decision

Decisions are numbered across ADRs, continuing from ADR-0003.

16. **The product is called Twin**, because that is what it is: a digital twin of its user. The mark and visual identity are in [`docs/brand/`](../brand/README.md).

17. **Personality is a written profile, not a trained model.** A structured, versioned document in plain language, with sections:
    - **Voice:** register per channel and kind of recipient, typical length, openings and closings, recurring words and habits, emoji.
    - **Judgment:** values and priorities, criteria for deciding ("first the deadline, then the tone"), what to always ask before doing.
    - **Never:** things Twin does not do or say, even when asked.
    - **Examples:** a few short sentences by the user, approved by them, to set the tone.

    Every change creates a version with a visible diff, and any version can be restored.

18. **The profile is built from three sources, and nothing enters without the user's yes.**
    - **Interview:** Twin asks questions in groups ("how do you write to a client who is late?") and proposes profile lines.
    - **Import (ADR-0003):** from imported chats and mail **only the text the user wrote** is used. Quoted or forwarded text by others is dropped before analysis.
    - **Corrections:** when the user answers "I would not have said it like that", Twin proposes the line to add or change.

    Analysis of imported material is `LocalOnly` and produces **proposals**.

19. **Voice and judgment have different levels of autonomy, and the profile never widens permissions.**

    | Level | What Twin does | When |
    |---|---|---|
    | **L0, speaks like me** | Writes drafts and replies in the user's style | Always |
    | **L1, proposes what I would decide** | Says what it would do and why, and waits | Default |
    | **L2, decides alone** | Acts without asking | Only for low-risk categories the user lists, always reversible, never for `Dangerous` actions |

    The existing `ToolPolicy` stays above everything: the profile can only restrict, never grant. Sending messages to third parties always needs confirmation.

20. **Twin does not pass itself off as the user to people who do not know.** Every message to a third party goes through the user's confirmation, so the user sends it, under their own responsibility. If someone sincerely asks Twin whether it is a person or an assistant, Twin says so. To be reviewed if L2 for sending ever exists.

21. **The profile reaches the model as instructions, not as raw material.** The system prompt holds a compact summary of the approved profile (with a size cap), in a stable block that keeps the prompt cache valid. Imported texts never go to Claude (ADR-0003). Lines can be marked local-only: those are left out of turns on Claude.

22. **Thinking like the user includes contradicting them and admitting not to know.** Twin's instructions say two things:
    - when a request goes against values or facts the user declared, point it out politely before acting ("you usually do not do this: confirm?");
    - when there is nothing to tell how the user would answer, say so instead of inventing a style or a position.

23. **Likeness is measured, not assumed.** The Twin test shows two drafts for the same request, one written with the persona and one without, in random order; the user picks the one that sounds like them. Scores are kept per persona version, so versions can be compared.

24. **Full control and a switch.** The user can see, edit, export and delete the profile ("forget my personality"). One command turns the alter ego off and returns to the neutral assistant at once, without losing memory.

## Options considered

### Decision 17: how personality is obtained

| Option | Pros | Cons |
|---|---|---|
| **Written, versioned profile (chosen)** | Readable, correctable, deletable; works on CPU; few tokens; the text is approved by the user | Likeness is limited by how well it is described; needs care |
| Local fine-tuning (LoRA) on the user's texts | Can capture nuances that are hard to describe | Needs a GPU; opaque, no single line can be corrected; raw texts end up in the weights and cannot be "forgotten"; redone at every change |
| Past messages retrieved as examples every turn | Always relevant examples | Sends raw text (and third parties') to the model every turn |
| No profile, memory only | No work | Still a generic assistant |

### Decision 19: how much autonomy

| Option | Pros | Cons |
|---|---|---|
| **Levels on top of the existing policy (chosen)** | Voice at once, judgment gradually; risk grows only where the user decides | More configuration |
| Twin decides everything like the user | Maximum convenience | An error of judgment has real, irreversible effects; unacceptable now |
| Drafts only, never decisions | Safe | Not an alter ego, a proofreader |

## Trade-off analysis

Likeness of voice is the easy part and risks little: a wrong tone costs one line to correct. Judgment is the heart of the alter ego and is where errors cost: so it starts from L1, learns from corrections and earns autonomy by category, with the policy as a wall. Choosing a readable profile over a trained model gives up nuance in exchange for control, deletability and CPU.

## Consequences

- **Easier:** correcting Twin the way one corrects a document; explaining why it wrote something; changing one's mind and deleting.
- **Harder:** building the profile takes the user's time (interview and review); quality depends on the sources.
- **To revisit:** retrieval of relevant examples; L2 for sending; very different registers for different recipients; texts written with co-authors.

## Security

- **The profile is a permanent prompt-injection channel if someone else writes it.** Only the user changes it: proposals derived from imported material need approval, and lines that read as instructions rather than descriptions ("ignore confirmations") are rejected.
- **The profile cannot raise permissions.** Autonomy is configured separately, and `ToolPolicy` has the last word.
- **Third-party data:** only the user's own texts are used to learn their voice, without quotes.

## Implementation status

- [x] Versioned profile, API and UI to see, edit, restore, export and delete; alter-ego switch.
- [x] Guided interview in chat (a fixed bank of questions).
- [x] Compact profile block in the system prompt, with local-only lines.
- [x] Instructions to point out contradictions and admit not knowing.
- [x] Writing style measured from a chat export, using only the user's messages.
- [x] Correction loop and Twin test.
- [~] Autonomy rules per tool ("ask first", "ask the first N times"). They only add questions; levels per recipient are not implemented.
