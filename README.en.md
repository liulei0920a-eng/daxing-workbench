# Daxing Workbench · 大星网络工作台

[简体中文](README.md) · **English**　|　[Marketplace](https://liulei0920a-eng.github.io/workbench-market/) · [Build a plugin](docs/plugins.en.md) · [Contribute](CONTRIBUTING.en.md)

A local-first desktop workspace for Windows and macOS built with Avalonia and .NET. Organize product photos, process articles, keep a local document library, schedule tasks or turn a recurring workflow into a plugin.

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

The first build downloads dependencies. The development profile and cache live under `.work`, separate from your installed app. Click **English** next to the version at the bottom right. Click **简体中文** to switch back. The app remembers your choice in the current data directory. Some runtime messages, backend errors and third-party content remain in their original language.

This is a source distribution. Installers are published separately under [Releases](https://github.com/liulei0920a-eng/daxing-workbench/releases). The public tree excludes the OCR model and character set. Recognition features that depend on them are unavailable. Full packaging requires appropriately licensed copies of common_old.onnx and charset_old.json. See [asset locations](docs/公开快照说明.md).

## Develop a plugin

Open the developer center in the marketplace, paste the [profit example](market/templates/profit.json) and preview the default inputs. Expected profit is CNY 25 with a 25% margin. You can install personal plugins locally. For distribution, send a PR to the [plugin community](https://github.com/liulei0920a-eng/workbench-market). Provide the UI, listing, permissions and usage guide in both Simplified Chinese and English.

[Plugin development](docs/plugins.en.md) · [Agent Skill](skills/daxing-plugin-dev/SKILL.md) · [Submission guide](https://github.com/liulei0920a-eng/workbench-market/blob/main/README.en.md) · [RPC reference](docs/api.md)

## Verify changes

```sh
python3 tools/dev.py test
python3 tools/dev.py probe
python3 tools/dev.py plugin-check
```

Tests use isolated data. Read the [contribution guide](CONTRIBUTING.en.md) before opening a PR. For security issues, use a private reporting channel and follow the [security policy](SECURITY.md). Project code is licensed under [Apache-2.0](LICENSE). See [NOTICE](NOTICE) and [third-party notices](THIRD_PARTY_NOTICES.md).
