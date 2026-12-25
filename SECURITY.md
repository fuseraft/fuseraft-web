# Security policy

## Reporting a vulnerability

Please don't open a public issue for a security problem. Report it privately on GitHub instead:

**[Report a vulnerability](https://github.com/fuseraft/fuseraft-web/security/advisories/new)**

Only the maintainers see the report. Please include:

- what an attacker could do, and what they'd need first (an account, an admin account, network access to the server);
- the steps to reproduce it, with the version (`fuseraft-web --version`) and the settings involved;
- whether the [sandbox](https://fuseraft.ai/fuseraft-web/deploy/public-server/) was on.

We'll work on a fix with you in the private advisory, and credit you when it's published unless you'd rather not be named.

A problem in the `fuseraft` CLI itself, rather than in fuseraft-web, belongs in
[fuseraft-cli's advisories](https://github.com/fuseraft/fuseraft-cli/security/advisories/new). If you're not sure which, report it here.

## Supported versions

| Version | Security fixes |
|---------|---------------|
| Latest release | ✅ Yes |
| Older releases | ❌ No: please upgrade |

Security fixes ship as a new patch release, and aren't backported to older minor versions. The container image bundles a `fuseraft` CLI version, so a CLI security fix is followed by a web patch release that bundles it. See
[Upgrading](https://fuseraft.ai/fuseraft-web/deploy/container/#upgrading) for the container image, and
[Verifying a release](https://fuseraft.ai/fuseraft-web/security/#verifying-a-release) to check a download or image before you run it.

## What's in scope

The [trust model](https://fuseraft.ai/fuseraft-web/security/#the-trust-model) says what fuseraft-web protects. Without the sandbox, accounts separate people who trust each other, and every agent runs as the server's OS user. So an agent reading another account's files on an unsandboxed server is expected, not a vulnerability. The same thing with the sandbox on is a vulnerability.

The [Security](https://fuseraft.ai/fuseraft-web/security/) page describes the controls in detail.
