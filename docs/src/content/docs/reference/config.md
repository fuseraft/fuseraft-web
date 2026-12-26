---
title: Configuration
description: Every appsettings.json key and environment variable fuseraft-web reads.
---

Settings come from `appsettings.json` next to the binary, or from environment variables. An
environment variable names a key with `__` between sections, so `Fuseraft:DataDirectory` is
`Fuseraft__DataDirectory`, and the first daemon's token is `Fuseraft__Daemons__0__Token`. Keep
secrets in the environment rather than the file.

## Server

| Key | Default | |
|---|---|---|
| `Fuseraft:Binary` | `fuseraft` | The fuseraft CLI: a path, or a name looked up on `PATH` and then in the installers' folders (`~/.local/bin` and `/usr/local/bin`, or `%LOCALAPPDATA%\fuseraft\bin` on Windows) |
| `Fuseraft:DataDirectory` | `~/.fuseraft-web` | Accounts, cookie-signing keys, saved daemons, and new accounts' homes and workspaces (mode 700) |
| `Fuseraft:RunSchedules` | `true` | Run every account's due [scheduled jobs](/fuseraft-web/guides/more/#schedule) once a minute |
| `Fuseraft:RunCrews` | `true` | Run every [shared crew](/fuseraft-web/guides/crews/)'s bot triggers once a minute |
| `Fuseraft:CrewTickMinutes` | `120` | The longest one crew's triggers may run before they're stopped |
| `Fuseraft:UnsandboxedCrews` | `false` | Run shared crews' bots with the sandbox off. They get none of the server's environment but can read what its account can. See [Where a crew runs](/fuseraft-web/guides/crews/#where-a-crew-runs) |
| `Fuseraft:KeyCertificate` | | A `.pfx` with an RSA key that encrypts the data-protection keys. See [Backups](/fuseraft-web/deploy/backups/#what-to-back-up-yourself) |
| `Fuseraft:Telemetry:OtlpEndpoint` | | Send [metrics](/fuseraft-web/deploy/monitoring/#metrics) over OTLP to this collector. The standard `OTEL_EXPORTER_OTLP_ENDPOINT` does the same. Added in v0.23.1 |
| `Fuseraft:PublicUrl` | | The address people reach the server at, such as `https://fuseraft.example.com`, for links in emails and webhooks |
| `Fuseraft:Audit:RecordAddresses` | `true` | Record the address each sign-in and change came from in the [audit log](/fuseraft-web/guides/audit/). They help an investigation, but they're personal data |
| `Fuseraft:Audit:RotateMb` | `50` | Start a new file of the audit log once `audit.jsonl` is this many megabytes; `0` keeps one file. See [Log files](/fuseraft-web/guides/audit/#log-files) |
| `Fuseraft:Audit:Directory` | | Keep the server's audit log here instead of the data directory, for a log forwarder. See [Reading the files](/fuseraft-web/guides/audit/#reading-the-files) |
| `Fuseraft:Audit:GroupReadable` | `false` | Make the audit log's files readable by the server account's group (mode 640). Needs `Fuseraft:Audit:Directory` |
| `Fuseraft:Audit:CheckpointMinutes` | `60` | How often the audit logs' heads go to admins' webhooks with audit checkpoints on, when a log changed. `0` turns them off. See [Keeping a copy off the server](/fuseraft-web/guides/audit/#keeping-a-copy-off-the-server) |
| `Fuseraft:Audit:CheckpointEmail` | | Addresses, comma-separated, emailed the audit logs' heads. Needs [email](#email) |
| `Fuseraft:Audit:CheckpointEmailMinutes` | `1440` | How often the heads are emailed, when a log changed |
| `Fuseraft:Audit:Forward` | | `stdout` to also print every line of the server's audit log to standard output, as written. Any other value stops the server from starting |
| `ASPNETCORE_URLS` | `http://localhost:5000` | Where to listen |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `false` | Trust `X-Forwarded-*` from a [reverse proxy](/fuseraft-web/deploy/reverse-proxy/). Only set it behind one |

Admins can change the `Fuseraft:Audit:*` settings other than `Directory` and `GroupReadable` on the
Audit page, with no restart. One set here wins and can't be changed there; see
[Settings](/fuseraft-web/guides/audit/#settings).

## CLI versions

Added in v0.24.0. See [CLI versions](/fuseraft-web/guides/more/#cli-versions).

| Key | Default | |
|---|---|---|
| `Fuseraft:Cli:Updates` | `true` | Let admins install, switch and remove fuseraft CLI versions on the System page. Off, the server runs `Fuseraft:Binary` only |
| `Fuseraft:Cli:ReleasesUrl` | GitHub's releases API for fuseraft-cli | Where releases are listed and downloaded from, such as a mirror. Signatures are still checked against fuseraft-cli's release workflow |
| `Fuseraft:Cli:TrustedRoot` | built in | A Sigstore `trusted_root.json` to check signatures against, if Sigstore's keys change before this server is upgraded |

## New releases

Added in v0.24.0. See [New releases](/fuseraft-web/guides/more/#new-releases).

| Key | Default | |
|---|---|---|
| `Fuseraft:Updates:Check` | `true` | Look for newer fuseraft Command releases twice a day and tell admins. It never upgrades the server |
| `Fuseraft:Updates:ReleasesUrl` | GitHub's releases API for fuseraft-web | Where releases are listed, such as a mirror |

## Backups

Added in v0.24.0. See [Backups](/fuseraft-web/deploy/backups/#backups-from-the-backups-page).

| Key | Default | |
|---|---|---|
| `Fuseraft:Backups:Directory` | `backups` in the data directory | Where backups made on the Backups page are written, such as another disk or a mounted share |
| `FUSERAFT_WEB_BACKUP_PASSPHRASE` (environment) | none | The passphrase scheduled backups are encrypted with, instead of one saved on the Backups page |

## Accounts

| Key | Default | |
|---|---|---|
| `Auth:LocalAccounts` | `true` | Username and password sign-in |
| `Auth:SessionHours` | `12` | How long a sign-in lasts without activity |
| `Auth:RequireTwoStep` | `None` | Whose password sign-ins must also take a code from an authenticator app: `None`, `Admins` or `Everyone`. See [Two-step sign-in](/fuseraft-web/guides/accounts/#two-step-sign-in) |
| `Auth:DefaultWorkspaceRoot` | `{data}/workspaces/{user}` | A new non-admin's [workspace root](/fuseraft-web/guides/accounts/#users-and-admins). `{data}` is the data directory, `{user}` the username |

## Sandbox

See [Open it to the public](/fuseraft-web/deploy/public-server/). Linux only; admins are never sandboxed.

| Key | Default | |
|---|---|---|
| `Fuseraft:Sandbox:Enabled` | `false` | Run non-admins' fuseraft processes in bubblewrap, seeing only their own home and workspaces, with network only through the egress proxy |
| `Fuseraft:Sandbox:AllowedHosts` | | More hosts agents may reach over HTTPS, besides the defaults. `*.example.com` allows its subdomains |
| `Fuseraft:Sandbox:UseDefaultHosts` | `true` | Allow the model providers fuseraft knows and the public git hosts |
| `Fuseraft:Sandbox:MaxRunning` | `2` | Chats and sessions one non-admin may run at once |
| `Fuseraft:Sandbox:MaxFileSizeMb` | `1024` | The largest file a sandboxed process may write |
| `Fuseraft:Sandbox:Bwrap` | `bwrap` | The bubblewrap executable |
| `Fuseraft:Sandbox:Socat` | `socat` | The socat executable, which carries a sandbox's proxy connections out |

## Single sign-on

See [Single sign-on](/fuseraft-web/guides/single-sign-on/). It's on when `Authority` and
`ClientId` are both set.

| Key | Default | |
|---|---|---|
| `Auth:Oidc:Authority` | | The provider's issuer URL |
| `Auth:Oidc:ClientId` | | |
| `Auth:Oidc:ClientSecret` | | Set it in the environment: `Auth__Oidc__ClientSecret` |
| `Auth:Oidc:DisplayName` | `single sign-on` | The sign-in button's label |
| `Auth:Oidc:Scopes` | `openid`, `profile`, `email` | |
| `Auth:Oidc:AutoProvision` | `false` | Create an account on first sign-in for an email in `AllowedEmailDomains` |
| `Auth:Oidc:AllowedEmailDomains` | | Domains (`example.com`) whose verified emails may get accounts |
| `Auth:Oidc:AdminEmails` | | Verified emails that get admin accounts on first sign-in |

## Email

For [notification emails](/fuseraft-web/guides/notifications/#email). Without `Host` and `From`, there's no email.

| Key | Default | |
|---|---|---|
| `Fuseraft:Email:Host` | | The SMTP server |
| `Fuseraft:Email:Port` | `587` | |
| `Fuseraft:Email:Security` | `StartTls` | `StartTls` (usually port 587), `Tls` (usually 465), or `None`. Use `None` only for a relay on the same machine |
| `Fuseraft:Email:From` | | The sender, such as `fuseraft <fuseraft@example.com>` |
| `Fuseraft:Email:UserName` | | Set it to sign in to the SMTP server; the password goes in `FUSERAFT_WEB_SMTP_PASSWORD` |
| `Fuseraft:Email:WaitMinutes` | `5` | How long an approval or question waits unanswered before it's emailed |
| `Fuseraft:Email:BatchSeconds` | `60` | How long to collect someone's notifications into one email |

## Webhooks

For [webhooks](/fuseraft-web/guides/notifications/#webhooks).

| Key | Default | |
|---|---|---|
| `Fuseraft:Webhooks:Enabled` | `true` | Send webhooks at all |
| `Fuseraft:Webhooks:AdminsOnly` | `false` | Only admins may add webhooks; other people's stop |
| `Fuseraft:Webhooks:AllowedHosts` | | Hosts webhooks may reach although they're on this machine or a private network, also over plain `http` |
| `Fuseraft:Webhooks:TimeoutSeconds` | `10` | How long to wait for a receiver to answer |

## Daemons

`Fuseraft:Daemons` is a list of [daemons](/fuseraft-web/guides/daemons/) to attach to. Each entry:

| Key | Default | |
|---|---|---|
| `Name` | | Shown on the Daemons page |
| `Url` | | The attach WebSocket, e.g. `wss://build-box.lan:24601/attach` |
| `Token` | | The daemon's token. Set it in the environment: `Fuseraft__Daemons__<n>__Token` |
| `CertificateSha256` | | Trust a self-signed `wss://` certificate by its SHA-256 fingerprint |
| `AutoConnect` | `true` | Connect when the server starts, and reconnect after a drop |
| `Users` | | Non-admin usernames who may send it tasks and answer their approvals |

## Environment variables

| Variable | |
|---|---|
| `FUSERAFT_WEB_KEY_CERT_PASSWORD` | The password for `Fuseraft:KeyCertificate` |
| `FUSERAFT_WEB_SMTP_PASSWORD` | The password for `Fuseraft:Email:UserName` |
| `FUSERAFT_WEB_PASSWORD` | The password for `fuseraft-web users add` and `passwd`, instead of a prompt |
| `FUSERAFT_HOME` | The first account's fuseraft home, instead of `~/.fuseraft` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Send [metrics](/fuseraft-web/deploy/monitoring/#metrics) over OTLP; `OTEL_EXPORTER_OTLP_PROTOCOL`, `OTEL_EXPORTER_OTLP_HEADERS` and `OTEL_SERVICE_NAME` work too |
