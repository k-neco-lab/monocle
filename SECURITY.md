# Security Policy

## Supported Versions

Security fixes are applied to the latest release on the `main` branch.

| Version | Supported |
| --- | --- |
| `main` / latest `0.10.x` | Yes |
| Earlier pre-releases | No |

## Reporting a Vulnerability

Please **do not** report security vulnerabilities through public GitHub issues.

Instead, report them privately using **GitHub Security Advisories** ("Report a vulnerability" under the repository's **Security** tab), providing:

- A clear description of the vulnerability and its potential impact
- Steps to reproduce or a minimal proof of concept
- Affected version / commit hash and Windows / SteamVR environment details

We aim to acknowledge reports within 72 hours and coordinate a fix and disclosure timeline with you.

## Security & Privacy Boundaries

Monocle is designed as a local developer and testing tool with the following explicit boundaries:

- **Local-only IPC**: The JSON-RPC 2.0 automation server (`\\.\pipe\monocle-rpc`) and shared memory (`Local\MonocleDriverState`) bind strictly to the local Windows session and do not expose network sockets.
- **Verified updates only**: The optional GitHub Releases auto-updater enforces trusted download origins (`github.com/k-neco-lab/monocle/releases/download/` / `objects.githubusercontent.com`), mandatory `SHA256SUMS.txt` verification, zip-slip path traversal checks, and zero telemetry/upload endpoints.
- **No OS desktop capture**: Monocle never invokes OS screen/desktop capture APIs; frame capture (`monocle.capturePng`) reads exclusively from Monocle's own internal Direct3D 11 VR render buffer.
- **Fail-open input hooks**: `Win32PhysicalMouseHook` (`WH_MOUSE_LL`) only suppresses physical mouse messages while Monocle VR capture is actively engaged, passes through software-injected events (`LLMHF_INJECTED` / `LLMHF_LOWER_IL_INJECTED`), and enforces a `500 ms` heartbeat fail-open watchdog so input cannot be permanently trapped.
- **Non-destructive SteamVR isolation**: `--sandbox` mode uses `VR_PATHREG_OVERRIDE` with temporary configuration directories and never modifies host SteamVR configuration files.
