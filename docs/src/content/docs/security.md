---
title: Security
description: For security reviewers. The trust model, how people sign in, what agents can reach, where secrets live, what the browser is told, the audit trail, and a checklist for a hardened server.
---

fuseraft-web lets people run AI agents that use shell, file and git tools on the server, or on
machines it's connected to. This page is for whoever has to sign off on that. It says what's
protected, how, and what isn't.

## At a glance

| Area | What fuseraft-web does |
|---|---|
| Sign-in | Passwords (PBKDF2-SHA256, 600,000 iterations), [two-step sign-in](/fuseraft-web/guides/accounts/#two-step-sign-in) with an authenticator app, and [single sign-on](/fuseraft-web/guides/single-sign-on/) with any OpenID Connect provider. Password sign-in can be turned off |
| Requiring a second factor | `Auth:RequireTwoStep` = `Admins` or `Everyone`; for single sign-on, require it at your provider |
| Revoking access | A disable, password change, role change or two-step reset applies at the account's next request, not when its cookie expires |
| Agent actions | Shell commands, file writes (with a diff), tool calls and handoffs wait for a person to [approve](/fuseraft-web/guides/approvals/) them, and every answer is audited |
| Isolating people | With the [sandbox](/fuseraft-web/deploy/public-server/), each non-admin's agents see only their own files and reach only allowed hosts |
| Secrets | Model keys go to each account's own processes only. Saved tokens and webhook headers are encrypted, and never shown again or logged |
| The browser | A strict Content Security Policy, no framing, and other [security headers](#in-the-browser) on every response |
| Audit | A [hash-chained log](/fuseraft-web/guides/audit/) of sign-ins, account and settings changes and approvals. Copies of its head go off the server so a rewrite shows, and it streams to Splunk or any SIEM |

## The trust model

Read this part first.

**Without the sandbox, accounts separate people who trust each other, not strangers.** Every agent
runs as the server's OS user. An agent's shell or file tools can reach whatever that user can,
including other accounts' homes and keys. Workspace roots limit what the UI lets someone pick, not
what an agent can do once it runs.

To serve people who shouldn't see each other's work, choose one of these:

- **Turn on the [sandbox](/fuseraft-web/deploy/public-server/)** (`Fuseraft:Sandbox:Enabled`). Every
  fuseraft process a non-admin starts runs in [bubblewrap](https://github.com/containers/bubblewrap):
  - the system is read-only;
  - only their own fuseraft home and workspaces are writable, and other accounts' homes and the
    server's data directory don't exist inside it;
  - it has its own process list, and none of the server's environment;
  - it has no network of its own. HTTPS goes through an egress proxy that connects only to
    [allowed hosts](/fuseraft-web/deploy/public-server/#allowed-hosts) on port 443, never to this
    machine, a private network or cloud metadata, whatever a name resolves to.

  The server refuses to start if the sandbox is on but doesn't work, so nobody runs unsandboxed by
  mistake.
- **Run one fuseraft-web per OS user or per container.**

**Admins are never sandboxed.** They can see and answer other people's session approvals, and
configure the server. Keep admin accounts for the people who run the server, and require two-step
sign-in for them.

The sandbox keeps people's files and secrets apart, not the machine's capacity. Cap CPU, memory and
processes for the service as a whole (see [What's still shared](/fuseraft-web/deploy/public-server/#whats-still-shared)).

## Signing in

- **Passwords** are at least 10 characters and stored as PBKDF2-SHA256 hashes. A check for an
  unknown username takes as long as one for a real one, so timing doesn't reveal which names exist.
- **Rate limits.** Password, code, setup and sign-up attempts are limited to 10 a minute per address.
- **Two-step sign-in.** Codes come from an authenticator app (TOTP). Each code works once. 5 wrong
  codes in a row stop the account taking codes for 15 minutes. The secret is encrypted with the
  server's data-protection keys, and recovery codes are stored only as hashes. Between the password
  and the code, the browser holds only an encrypted note that lasts 10 minutes and grants nothing.
- **Single sign-on.** An identity is matched on issuer and subject, never on email. An unverified
  email never gets an account, and automatic accounts can be limited to your domains. Set
  `Auth:LocalAccounts` to `false` to allow single sign-on only.
- **Sessions.** The cookie is `HttpOnly` and `SameSite=Lax`, and `Secure` behind HTTPS. A sign-in
  ends after 12 hours without activity (`Auth:SessionHours`). Each account carries a stamp that a
  password change, disable or two-step reset replaces, which ends its other sign-ins at their next
  request. Open pages end too.
- **Recovering an admin** works from a shell on the server (`fuseraft-web users …`), and the shell
  commands are audited with the OS account that ran them.

## What agents can do

- **Approvals.** Agents ask before they run a command, write a file or call a tool. The answer can be
  Approve or Deny, or in a chat, Always or Never for that folder. Only a session's owner and admins can
  answer for it, and a chat's approvals are only ever its owner's. Every answer is in the audit log
  with who gave it and from where.
- **Automatic answers are opt-in.** Someone in a chat can turn on an [approval
  policy](/fuseraft-web/guides/approvals/#approval-policy), where a small model approves the calls a
  rule allows. Decide whether your people may use it.
- **fuseraft's own limits** apply inside every agent: `.env` files are never readable, nor are SSH
  keys and other credential files by default, and the shell tool refuses destructive commands and
  `sudo`. See fuseraft's
  [Security](https://fuseraft.ai/fuseraft-cli/security/) page.
- **Daemons** on other machines are reached over TLS with a token. A `read` token only watches.
  Admins choose who may use each daemon, and a person sees and answers only the tasks they sent.

## Secrets

- **Model API keys** are given only to the fuseraft processes of the account that owns them, through
  their environment. With the sandbox, a non-admin's keys are kept outside anything their agents can
  write.
- **Daemon tokens, MCP server tokens and webhook headers** are encrypted with ASP.NET Core data
  protection. Once saved, they're never shown again and never written to the audit log.
- **The data-protection keys** are in the data directory (mode 700), unencrypted by default on
  Linux. The server says so at startup. Set
  [`Fuseraft:KeyCertificate`](/fuseraft-web/deploy/backups/) to a certificate kept elsewhere, so a
  copy of the data directory alone can't forge a sign-in or decrypt a token.
- **Server secrets** such as the OIDC client secret and SMTP password belong in the environment, or
  in a root-owned `EnvironmentFile=`, not in `appsettings.json`. Sandboxed processes get none of the
  server's environment.

## In the browser

Every response carries:

| Header | Value | Why |
|---|---|---|
| `Content-Security-Policy` | `default-src 'self'; script-src 'self'; img-src 'self' data:; frame-ancestors 'none'; form-action 'self'; object-src 'none'; …` | Only this server's scripts run. Images come only from this server, so a model's reply steered by something it read can't send data to another site in an image's address |
| `X-Frame-Options` | `DENY` | No other site can frame the pages, so an Approve button can't be clickjacked |
| `X-Content-Type-Options` | `nosniff` | |
| `Referrer-Policy` | `same-origin` | Setup and invite links carry their code in the address |
| `Cross-Origin-Opener-Policy`, `Cross-Origin-Resource-Policy` | `same-origin` | |
| `Permissions-Policy` | camera, microphone, location, payment and device access off | |
| `Strict-Transport-Security` | | Sent over HTTPS, so browsers keep using it |

Model replies are rendered as Markdown with HTML turned off, and links are limited to `http`, `https`
and `mailto`. Forms carry antiforgery tokens.

## What leaves the server

- **Prompts, code and tool output go to the model provider** each account chooses. fuseraft-web has
  no data-loss prevention of its own. With the sandbox, the allowed-hosts list is the limit on where
  agents can send anything. Without it, agents can reach whatever the server can.
- **Webhooks** refuse this machine, private networks and cloud metadata unless you allow a host, and
  each request is signed the [Standard Webhooks](https://www.standardwebhooks.com/) way.
- **Email** goes only to addresses people confirmed or admins set, over STARTTLS or TLS by default.
- **The audit log** goes where you send it (see below).

## Audit and evidence

The [audit log](/fuseraft-web/guides/audit/) records sign-ins (failed ones too, with the reason),
two-step changes, account, invite and settings changes, approvals, daemon access and crew changes.
Each line names who did it, how and from which address. Passwords, codes, keys and tokens are never
written to it.

Each line carries the hash of the one before, so an edit breaks the chain. The log's head goes
somewhere the server's admins can't change: webhooks, an auditor's email, or standard output. That
way, rewriting the whole log shows too. Pin those settings in the server's configuration so a stolen
admin password can't turn them off. Lines stream to Splunk's HTTP Event Collector or any SIEM with
retries and no gaps, and `verify.py` checks a log without fuseraft.

## Updates and supply chain

- Packages carry their own .NET runtime, and CI fails a build whose runtime isn't the latest .NET 10
  patch, so a release never ships a runtime with known fixes missing.
- fuseraft-web reaches fuseraft only by running its CLI and speaking a versioned protocol, so the two
  are updated separately. The [container image](/fuseraft-web/deploy/container/) pins the CLI
  version it ships.
- From v0.23.1, each release lists every archive's SHA-256 in `SHA256SUMS`, signed with
  [Sigstore](https://www.sigstore.dev/) by the release build itself (keyless: the signature names
  the repository and workflow that made it, and is logged publicly), and ships a CycloneDX SBOM
  (`fuseraft-web-<version>.cdx.json`) of every package the server is built from.
- The container image is signed the same way, by digest, and carries its SBOM and build provenance
  as OCI attestations. The image checks the SHA-256 of the fuseraft CLI it bundles.
- The fuseraft CLI's installers and `fuseraft update` check every download against its release's
  `SHA256SUMS`, and refuse one that doesn't match.

### Verifying a release

With [cosign](https://docs.sigstore.dev/cosign/system_config/installation/), check that the
checksums came from this repository's release build, then that your download matches them:

```bash
cosign verify-blob --bundle SHA256SUMS.sigstore.json \
  --certificate-identity-regexp '^https://github.com/fuseraft/fuseraft-web/' \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com SHA256SUMS
sha256sum --check --ignore-missing SHA256SUMS
```

And the image:

```bash
cosign verify ghcr.io/fuseraft/fuseraft-web:0.23.1 \
  --certificate-identity-regexp '^https://github.com/fuseraft/fuseraft-web/' \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com
docker buildx imagetools inspect ghcr.io/fuseraft/fuseraft-web:0.23.1 --format '{{ json .SBOM }}'
```

The SBOM goes to any scanner that reads CycloneDX, such as Grype, Trivy or Dependency-Track.

## Supported versions

Security fixes go into the latest release, as patch releases, and aren't backported. A critical
problem gets a fix within 14 days of being confirmed, a high one within 30 days. A fix to the bundled
`fuseraft` CLI or .NET runtime is followed by a web patch release on the same timeline. Running a
minor tag such as `0.23` gets you patch releases when you recreate the container. Every release can
be upgraded to from earlier ones, and one that ever needs a manual step says so at the top of its
release notes. [SECURITY.md](https://github.com/fuseraft/fuseraft-web/blob/main/SECURITY.md#supported-versions)
has the full policy and the supported platforms.

## Reporting a vulnerability

Report security problems privately on GitHub:
[report a vulnerability](https://github.com/fuseraft/fuseraft-web/security/advisories/new). Only the
maintainers see it, and the fix is worked out with you in a private advisory before it's published. See
[SECURITY.md](https://github.com/fuseraft/fuseraft-web/blob/main/SECURITY.md) for what to include and
what's in scope.

## A hardened server

1. Serve it only behind a [TLS reverse proxy](/fuseraft-web/deploy/reverse-proxy/), bound to
   `127.0.0.1`.
2. Use [single sign-on](/fuseraft-web/guides/single-sign-on/) with multi-factor sign-in required at
   your provider. Set `Auth:LocalAccounts` to `false`, or keep passwords with
   `Auth:RequireTwoStep` set to `Everyone`, or at least to `Admins`.
3. Keep admins few. Everyone else is a user.
4. For anyone you wouldn't give a shell on the server, turn on the
   [sandbox](/fuseraft-web/deploy/public-server/) and keep its allowed hosts short.
5. Set [`Fuseraft:KeyCertificate`](/fuseraft-web/deploy/backups/), with the certificate outside the
   data directory.
6. Keep secrets in the environment or a root-owned `EnvironmentFile=`.
7. Send audit checkpoints to someone outside the team that runs the server, stream every line to your
   SIEM, and pin both in the configuration.
8. Cap the service's CPU, memory and processes in its systemd unit.
9. Back up the data directory and the key certificate separately (see
   [Backups](/fuseraft-web/deploy/backups/#what-to-back-up-yourself)).
