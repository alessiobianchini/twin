# Fact extraction eval

`tests/Twin.Brain.Tests/Eval/extraction-cases.json` holds 52 invented messages (Italian and English): some with expected facts, some with none
(questions, requests, thanks) and some with a secret that must never be extracted. Each expected fact is a group of keywords; a fact
is *found* when one extracted fact contains all of them (case-insensitive). Run it against any OpenAI-compatible model:

```powershell
$env:TWIN_EVAL_ENDPOINT = 'http://localhost:8000/v1'
$env:TWIN_EVAL_MODEL = 'qwen3.8-flash-next'
dotnet test tests/Twin.Brain.Tests --filter "FullyQualifiedName~Baseline_of_the_configured_model" --logger "console;verbosity=detailed"
```

Without the two variables the run is skipped. It uses the same prompt and parser as the Brain (`FactExtraction`) and the same
"thinking off" setting, and fails if a secret leaks into a fact.

## Reading the numbers

- **Recall**: expected groups found / expected groups.
- **Precision**: extracted facts that match an expected group / all extracted facts. It is a lower bound: a correct fact the case
  did not list (for example "goes running three times a week") counts as a miss. Use it to compare prompts and models, not as an absolute.
- Keyword matching has blind spots: a fact split in two sentences ("sister is Emma", "sister lives in Dublin") is not found as one group.

## Baseline (2026-12-23, `qwen3.8-flash-next` on vLLM, thinking off)

| Prompt | Precision | Recall | Leaked secrets |
|---|---|---|---|
| Before: "in the user's language", Italian examples only | 63% | 89% | 0 |
| After: "same language as the message" plus an English example | 67% | 91% | 0 |

The set has grown since, with long messages (1,200 to 1,300 characters, read in two pieces) and messages packed with several facts:

| Set | Precision | Recall | Leaked secrets |
|---|---|---|---|
| 40 cases (2026-12-27) | 65% | 90% | 0 |
| 48 cases | 73% | 93% | 0 |
| 52 cases | 73% | 94% | 0 |

> The wording of nine cases changed after these runs, so the 52-case row is not exactly comparable with a run on the current file.

The finding behind the change: with Italian-only examples the model answered **English messages with Italian facts**. The extra
example fixed that. In that run the 12 messages with no fact produced no fact, and none of the three secrets (wifi password, IBAN, PIN) was extracted;
a bank name next to an IBAN was.

## Not covered

One model, one run (temperature 0): no variance. Imports accept more facts per piece than single messages, and that limit has a unit test instead.
