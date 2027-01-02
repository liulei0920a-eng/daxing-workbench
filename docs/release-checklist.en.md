# Release Checklist

For the full packaging, signing, and publishing flow, see the
[Packaging and Signing Guide](packaging-and-signing.en.md).

One theme per release, patch version +1. If any step fails, stop: do not
commit, push, or publish packages, and report the failed step and the next
action. Never report a check that did not run as passed.

## 1. Baseline

- The working tree is clean (`git status` shows no uncommitted changes);
  stop instead of overwriting someone else's changes.
- Local HEAD matches `main` on both GitHub and Gitee; investigate any
  mismatch before changing anything.
- Change the version only in the root `version.json` (patch +1, `build` set
  to today's date, `env` unchanged unless the environment layer changed),
  and add a matching section to `docs/CHANGELOG.md`.
- The tag is `v<version>` and must match `version.json`.

## 2. Gate (before pushing)

```bash
python tools/dev.py build
python tools/dev.py test
python tools/dev.py probe
```

Add `python tools/dev.py plugin-check` when plugins are involved. Commit
only after all checks pass.

## 3. Commit and dual-platform sync

1. Commit only this release's theme files, naming the theme and version.
2. Push `main` and the `v<version>` tag to GitHub.
3. Fast-forward Gitee from the published GitHub branch with the
   `sync-gitee.command` mechanism and push the same tag to Gitee;
   stop on a non-fast-forward, never force-push.
4. Verify with `git ls-remote` that GitHub and Gitee `main` hashes match.

Never write credentials, tokens, or signing keys into the repository,
scripts, or logs; read them only from the local login state, environment
variables, or the user directory.

## 4. Packaging

- macOS: `./build_mac.sh arm64`, producing
  `dist-mac/DailyCheckin-<version>-arm64.dmg` and the signed manifest in
  the same folder.
- Windows: on the Windows packaging machine, run the existing chain
  `tools/build.py` → `tools/make_release.py` (signed manifest; the key
  defaults to `~/.workbuddy/dx-release-signing-key.pem` or
  `DXB_SIGNING_KEY`) → `tools/make_installer.py` (NSIS) →
  `tools/publish_release.py`. If the machine is offline or unreachable,
  skip it and report that; do not pretend it finished.
- Artifacts do not go into the source repository; publish them through
  GitHub / Gitee Releases as today.
- Verify artifacts against the manifest before publishing:

```bash
python tools/dev.py verify-release --manifest <release-manifest.json>
```

Rebuild after any source or artifact change; never rename an old package
as a new version.

## 5. Report

Each release report includes the theme, version, gate results, GitHub and
Gitee `main` hashes, and the Mac/Windows artifacts and their locations;
for failures or skips, state the reason and the next step. Keep local
passes, CI passes, and on-device acceptance clearly separate.
