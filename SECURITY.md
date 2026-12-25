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

fuseraft-web ships often, and any release can be upgraded to the latest one, so only the latest release gets fixes:

| Version | Security fixes |
|---------|---------------|
| Latest release | ✅ Yes |
| Older releases | ❌ No: upgrade to the latest |
| The last 0.x release, once 1.0 ships | ✅ For 6 months after 1.0 |

- **Fixes ship as patch releases** (for example 0.23.1 → 0.23.2) and aren't backported. Run a minor tag such as `0.23` to get them by recreating the container, without taking a new minor version. See [Upgrading](https://fuseraft.ai/fuseraft-web/deploy/container/#upgrading).
- **Upgrading is safe.** A release reads the data directory (accounts, settings, audit logs) that earlier releases wrote. A release that ever needs a manual step says so at the top of its release notes. Back up before upgrading anyway, as the deploy docs describe.
- **Bundled code counts.** The image bundles the `fuseraft` CLI and the .NET runtime. A security fix in either is followed by a web patch release that bundles it, within the same target. So is a known vulnerability in a dependency that's exploitable through fuseraft-web.
- **Platforms:** the container image (linux/amd64 and linux/arm64) and the Linux service install are the supported ways to run a production server; CI tests on Linux and builds the image for every change. The Windows and macOS builds are for local use. CI tests Windows but not macOS.

Every release ships `SHA256SUMS`, its Sigstore signature and an SBOM, and the image is signed. [Verifying a release](https://fuseraft.ai/fuseraft-web/security/#verifying-a-release) shows how to check them.

## Response timeline

| Milestone | Target |
|-----------|--------|
| Acknowledgement | Within 5 business days |
| Initial assessment | Within 10 business days |
| Fix released: critical | Within 14 days of confirming it |
| Fix released: high | Within 30 days |
| Fix released: medium or low | Within 90 days |
| Public disclosure | After a fix is released, coordinated with you |

Severity follows [CVSS v3.1](https://www.first.org/cvss/v3-1/) ratings. If a fix will take longer than the target, we'll say so and give a mitigation or workaround if there is one.

## What's in scope

The [trust model](https://fuseraft.ai/fuseraft-web/security/#the-trust-model) says what fuseraft-web protects. Without the sandbox, accounts separate people who trust each other, and every agent runs as the server's OS user. So an agent reading another account's files on an unsandboxed server is expected, not a vulnerability. The same thing with the sandbox on is a vulnerability.

The [Security](https://fuseraft.ai/fuseraft-web/security/) page describes the controls in detail.
