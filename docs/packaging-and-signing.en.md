# Packaging and Signing Guide

This guide documents how Daxing Workbench is packaged, signed, and
published, for maintainers and agents. For the per-release execution
order, see the [Release Checklist](release-checklist.en.md); this guide
explains how each step works, where artifacts land, and where to stop
on failure.

The root `version.json` is the single source of truth for the version
(v2.4.21 at the time of writing, 2027-01-02, environment layer env v3).
Version, tag, and manifest must agree; tags look like `v<version>`.

## Overview

```text
change code/docs -> build/test/probe gate -> commit -> push GitHub main + tag
-> sync Gitee and verify both hashes match -> macOS package (dmg + signed manifest)
-> Windows package (Setup.exe + code.zip + signed manifest) -> publish releases
-> report (theme, version, gate results, both hashes, artifact locations)
```

If any step fails, stop: do not commit, push, or publish, and report the
failed step and the next action. Never report a check that did not run
as passed, and never rename an old package as a new version.

## Twice-daily releases and the gate

Releases run twice a day, morning and afternoon, one theme each, patch
version +1. All three gate checks must pass before committing:

```bash
python tools/dev.py build
python tools/dev.py test
python tools/dev.py probe
```

Add `python tools/dev.py plugin-check` when plugins are involved. Tests
use isolated data and never touch the installed app's configuration.
Stop and investigate if the working tree has someone else's uncommitted
changes or the local baseline differs from GitHub/Gitee; never overwrite
or force-push.

## Signing

- Release manifests are signed with RSA-PSS + SHA-256. The client ships
  the public key and verifies version, platform, architecture, file
  size, and SHA-256. Missing/bad signatures, platform or architecture
  mismatch, downgrades, or tampered files stop the update.
- The public key lives in the repository:
  `release/release-manifest-public-key.pem`.
- The private key stays only on the maintainer's machine or in a
  protected CI secret. Never write it into the repository, scripts, or
  logs. `tools/release_sign.py` reads it in this order:
  1. The `DXB_SIGNING_KEY` environment variable: a value starting with
     `-----BEGIN` is treated as PEM text, otherwise as a key file path;
  2. Otherwise the default path `~/.workbuddy/dx-release-signing-key.pem`
     (`%USERPROFILE%\.workbuddy\dx-release-signing-key.pem` on Windows).
- Restrict the key file so only the maintainer account and the system
  can read it. When packaging on a new machine, the maintainer places
  the key at the default path personally; never send it through chat,
  the repository, or logs.
- Always verify after signing. Packaging scripts self-verify with the
  public key; verify independently before publishing:

```bash
python tools/dev.py verify-release --manifest <release-manifest.json>
```

## macOS packaging

From the repository root on the Mac:

```bash
./build_mac.sh arm64
```

Artifacts land in `dist-mac/`:

- `DailyCheckin-<version>-arm64.dmg`
- the signed release manifest in the same folder

Verify the manifest and record the dmg SHA-256:

```bash
python tools/dev.py verify-release --manifest dist-mac/release-manifest.json
shasum -a 256 dist-mac/DailyCheckin-<version>-arm64.dmg
```

macOS releases are published to GitHub Releases; the client checks
GitHub for updates.

## Windows packaging

Run on the Windows packaging machine, which uses a portable toolchain
(.NET 10 SDK, Python 3.13, NSIS 3); pass explicit paths when the tools
are not on the system PATH. Sync the source either by pulling the
official `main` with git or by copying a snapshot of the pushed tag
into a fresh release folder on the machine; either way, confirm
`version.json` matches the tag first.

The chain runs in a fixed order:

```text
python tools/build.py            # UI + core + environment layer
python tools/make_release.py     # code package + signed manifest (signs unless --defer-signing)
python tools/make_installer.py --nsis <path to makensis.exe> --archives <folder with env ZIPs>
python tools/publish_release.py --keep   # publish to Gitee Releases
```

Notes:

- `make_release.py` produces `DailyCheckin-<version>-code.zip` and the
  signed manifest `DailyCheckin-<version>-manifest.json`. With
  `--defer-signing` the manifest is unsigned; rerun without it and
  verify before a formal release.
- `make_installer.py` uses NSIS to produce
  `DailyCheckin-<version>-Setup.exe`. When the environment layer
  (env v3, two volumes) is unchanged, reuse the published volumes;
  only rerun `make_env.py` / `publish_env.py` when dependencies change.
- Pass the publishing token only through an environment variable, or
  publish through the maintainer's securely stored credential calling
  the Gitee API. Never write tokens into the repository, scripts, or logs.
- Windows releases are published to Gitee Releases; the client checks
  Gitee for updates. Artifacts do not go into the source repository.
  After publishing, confirm the release attachments match local hashes.
- If the packaging machine is offline or unreachable, skip the Windows
  package and report it; do not pretend it finished.

## Dual-platform sync and verification

1. Commit only this release's theme files, naming theme and version.
2. Push `main` and the `v<version>` tag to GitHub.
3. Fast-forward Gitee from the published GitHub branch with the
   `sync-gitee.command` mechanism and push the same tag; stop on a
   non-fast-forward, never force-push.
4. Verify both platforms match:

```bash
git ls-remote https://github.com/liulei0920a-eng/daxing-workbench.git refs/heads/main
git ls-remote https://gitee.com/ldaxing/daxing-workbench.git refs/heads/main
```

5. Pushing source alone does not trigger client updates; the platform
   package and its signed manifest must be published to the release
   page. Release attachments have a quota, so only the most recent
   releases are kept, per the publishing script's policy.

## This update (v2.4.21)

- Added the bilingual [Release Checklist](release-checklist.en.md) /
  [发布检查清单](release-checklist.md): baseline checks, pre-push gate,
  dual-platform sync verification, Mac/Windows packaging with signed
  manifest verification, and per-release report contents.
- Added this guide documenting packaging, signing, and publishing,
  maintained in both Simplified Chinese and English.
- Documentation improvements do not bump the version on their own; the
  version still follows `version.json` and the release pages, and
  whether a platform package is published is determined by its release
  page.
