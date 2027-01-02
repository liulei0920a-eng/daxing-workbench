# Daxing Workbench · 大星网络工作台

[简体中文](README.md) · **English**　|　[Official website](https://52agent.cn) · [Marketplace](https://liulei0920a-eng.github.io/workbench-market/) · [Build a plugin](docs/plugins.en.md) · [Contribute](CONTRIBUTING.en.md)

A local-first desktop workspace for Windows and macOS built with Avalonia and .NET. Organize product photos, process articles, keep a local document library, schedule tasks or turn a recurring workflow into a plugin. Your data stays on your machine, and agent tools such as WorkBuddy, Doubao, and Codex can build plugins directly.

Current version: **v2.4.22** (2027-01-02). This release links the official website [52agent.cn](https://52agent.cn): product overview, installer downloads and the documentation center, with installers synced on every update; the in-app Publishing → Source code menu now includes the official website. Platform packages follow the release pages: macOS on [GitHub Releases](https://github.com/liulei0920a-eng/daxing-workbench/releases), Windows on [Gitee Releases](https://gitee.com/ldaxing/daxing-workbench/releases).

| Start here | What you can do |
| --- | --- |
| Workspace | Reorder cards, pin tools and choose a startup page |
| Plugin marketplace | Review permissions, install community plugins and download the developer Skill |
| Developer center | Preview a JSON plugin, try a profit or inventory template and install locally |
| Settings & updates | Manage storage, back up settings and optionally connect your own MySQL server |

Core features work offline without Docker or a remote database. Online services and sync require a connection and your own credentials. Native plugins may run with the full permissions of the application. Check their source before installing.

## Run from source

Install Git, the .NET 10 SDK and Python 3.9 or newer (3.13 recommended). On Windows you can substitute python for python3.

```sh
git clone https://github.com/liulei0920a-eng/daxing-workbench.git
cd daxing-workbench
python3 tools/dev.py build
python3 tools/dev.py run
```

The first build downloads dependencies. The development profile and cache live under `.work`, separate from your installed app. Bilingual mode is global: switch **English / 简体中文** from the top bar or the bottom-right status bar; on macOS the top entry lives in the View menu. The app remembers your choice in the current data directory. Some runtime messages, backend errors and third-party content remain in their original language.

**First upgrade to v2.4.18**　The release signing key has changed. Install this release manually once, then resume in-app updates. Open Publishing → Source code to view GitHub and Gitee.

Public packages omit optional OCR assets. If licensed, place matching common_old.onnx and charset_old.json files in the models folder shown on the check-in page, then restart the app. Skip this step if you do not need OCR.

Select **Settings & updates → About & updates → Update now**. No repository or access token is required. macOS uses [GitHub Releases](https://github.com/liulei0920a-eng/daxing-workbench/releases) and Windows uses [Gitee Releases](https://gitee.com/ldaxing/daxing-workbench/releases). Updates require a published package for your platform and its signed manifest. Pushing source code alone does not trigger an update.

The public tree excludes the OCR model and character set. To enable recognition, supply your own licensed copies locally. See [asset locations](docs/公开快照说明.md).

## Develop a plugin

Open the developer center in the marketplace, paste the [profit example](market/templates/profit.json) and preview the default inputs. Expected profit is CNY 25 with a 25% margin. You can install personal plugins locally. For distribution, send a PR to the [plugin community](https://github.com/liulei0920a-eng/workbench-market). Provide the UI, listing, permissions and usage guide in both Simplified Chinese and English.

[Plugin development](docs/plugins.en.md) · [Agent Skill](skills/daxing-plugin-dev/SKILL.md) · [Submission guide](https://github.com/liulei0920a-eng/workbench-market/blob/main/README.en.md) · [RPC reference](docs/api.md)

[Release Checklist](docs/release-checklist.en.md) · [Packaging and Signing Guide](docs/packaging-and-signing.en.md) · [Changelog](docs/CHANGELOG.md)

## Verify changes

```sh
python3 tools/dev.py test
python3 tools/dev.py probe
python3 tools/dev.py plugin-check
```

Tests use isolated data. Read the [contribution guide](CONTRIBUTING.en.md) before opening a PR. For security issues, use a private reporting channel and follow the [security policy](SECURITY.md). Project code is licensed under [Apache-2.0](LICENSE). See [NOTICE](NOTICE) and [third-party notices](THIRD_PARTY_NOTICES.md).
