# Security policy

Twin reads mail, remembers personal facts and can act for its user, so security reports are very welcome.

## Reporting a vulnerability

**Please do not open a public issue.** Use GitHub's private reporting: on the repository's **Security** tab, choose **Report a vulnerability**. Include what you did, what happened, and the version or commit. Leave out real personal data and keys.

This is a project maintained by one person in their spare time. Reports are handled on a best-effort basis, and there is no bug bounty. You will be credited in the advisory unless you prefer not to be.

## Supported versions

Only the latest release and `main` receive fixes while Twin is pre-1.0.

## What is in scope

- Getting past authentication, device tokens or the lock-out for wrong keys
- Making Twin run an action that should have asked for confirmation, including through prompt injection in an email, page or document
- Leaks of keys, OAuth tokens or facts through logs, the audit log, URLs or error messages
- Reaching the local network through profile import

## Known limits, by design

These are documented and are not vulnerabilities by themselves:

- Facts, documents and conversations are stored unencrypted in Postgres; only linked accounts' tokens are encrypted.
- The API is meant for `127.0.0.1`, a private network or a TLS proxy. Exposing it directly to the internet is not supported.
- One user per instance: whoever holds the key has full access.
- The model can be wrong or manipulated. The tool policy limits what it can do; it does not make its text trustworthy.

The controls in place are described in the [enterprise guide](docs/enterprise.md#3-security-controls-in-place).
