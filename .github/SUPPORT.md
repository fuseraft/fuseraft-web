# Support

## Documentation

The docs at [fuseraft.ai/fuseraft-web](https://fuseraft.ai/fuseraft-web/) are the best first stop:

| Doc | What it covers |
|-----|----------------|
| [Container](https://fuseraft.ai/fuseraft-web/deploy/container/) | Running the image, upgrading and rolling back |
| [Service](https://fuseraft.ai/fuseraft-web/deploy/service/) | Running it as a systemd service, backups |
| [Health checks and metrics](https://fuseraft.ai/fuseraft-web/deploy/monitoring/) | `/healthz`, `/readyz`, OpenTelemetry metrics and alerts |
| [Security](https://fuseraft.ai/fuseraft-web/security/) | The trust model, sign-in, the sandbox and verifying a release |
| [Configuration](https://fuseraft.ai/fuseraft-web/reference/config/) | Every setting |

The `fuseraft` CLI that the server runs has its own docs at [fuseraft.ai/fuseraft-cli](https://fuseraft.ai/fuseraft-cli/).

## Issues

For bug reports and feature requests, [open an issue](https://github.com/fuseraft/fuseraft-web/issues/new). Include the version (`fuseraft-web --version`), how you run it (container or service) and what you expected to happen.

Search existing issues first: it may already be reported.

## Security problems

**Don't open a public issue for a security problem.** Report it privately as described in [`SECURITY.md`](../SECURITY.md), which also says which versions get fixes.
