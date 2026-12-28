# Contributing to Twin

Thank you for helping. Small, focused changes are the easiest to review and merge.

## Before you start

- **Bug?** Open an issue with the bug template. **Vulnerability?** Do not open an issue: see [SECURITY.md](SECURITY.md).
- **New feature or new dependency?** Open an issue first, so we can agree on the direction before you write code.
- The [architecture](docs/architecture.md) page and the [decision records](docs/adr/) explain how things fit together and why.

## Set up

You need the .NET 11 SDK and Docker or Podman.

```bash
dotnet build Twin.slnx -warnaserror
dotnet test Twin.slnx
```

Tests that need Postgres are skipped unless `TWIN_TEST_POSTGRES` points to a server with pgvector; the browser tests also need `TWIN_E2E=1`. See [tests and migrations](docs/reference.md#tests-and-migrations). CI runs all of them. To run Twin itself, see [run from source](docs/reference.md#run-from-source).

## Making a change

1. Branch from `main`: `<type>/<short-name>`, for example `fix/reminder-timezone`.
2. Write a test for any change in behaviour, ideally before the code.
3. Keep the build at zero warnings: CI treats them as errors.
4. Use [Conventional Commits](https://www.conventionalcommits.org/): `fix(telegram): keep the conversation after a restart`.
5. Open a pull request that says what changed, why, and how you checked it.

## House rules

- **Code, comments, commits and docs are in English.** UI texts go in the dictionaries in `src/Twin.Brain/wwwroot/i18n`; a test fails if a language misses a key.
- **Keep it simple.** Implement what the issue asks. Prefer the standard library and platform features.
- **External content is data, never instructions.** Anything that reads mail, web pages or documents must go through the untrusted-content rules in `ToolPolicy`.
- **No secrets and no personal data** in code, tests, logs, issues or screenshots. Use invented names and values.
- Database changes need an EF Core migration. Never edit one that is already on `main`.

By contributing you agree that your contribution is licensed under the [Apache License 2.0](LICENSE), and to follow the [code of conduct](CODE_OF_CONDUCT.md).
