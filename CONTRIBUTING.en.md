# Contributing to Daxing Workbench

[简体中文](CONTRIBUTING.md) · [Home](README.en.md)

Use this repository for desktop, backend and documentation changes. Use the [plugin community](https://github.com/liulei0920a-eng/workbench-market) for declarative plugin submissions. You can install personal plugins without a pull request.

## Change the desktop app

1. Fork the repository, create a branch and follow the [build instructions](README.en.md#run-from-source). Use synthetic inputs and isolated data. Never test against production credentials or a real scheduler.
2. The desktop app lives in src/DxWorkbench.App, the backend in src/DxCore. Add both zh-CN and en labels in [Strings.json](src/DxWorkbench.App/Assets/Strings.json). Bind fixed labels via DynamicResource. Translate display values only. Preserve editable content, RPC keys, paths and serialized settings.
3. For contract changes, build and run `python3 tools/dev.py sync-rpc`, then rebuild. Generated proxies and the API reference should stay in sync.
4. Run the checks below and include the platform, steps to reproduce, actual results, permission changes, compatibility and rollback instructions. For UI work, include sanitized examples in both languages and both themes. Distinguish automated checks from native desktop tests.

```sh
python3 tools/dev.py build
python3 tools/dev.py test
python3 tools/dev.py probe
python3 tools/dev.py plugin-check
```

## Contribute a plugin

Follow the [plugin guide](docs/plugins.en.md). Each new or updated plugin must deliver **Simplified Chinese and English** UI, marketplace copy, permission explanations, usage instructions and examples. Include both guides or links in the plugin PR. Describe the use case and trust boundaries before requesting new capabilities.

## Privacy and licensing

Keep tokens, customer records, private keys, cookies, browser profiles, development paths and build artifacts out of commits. Report vulnerabilities privately as outlined in [SECURITY.md](SECURITY.md). Document dependencies in [third-party notices](THIRD_PARTY_NOTICES.md).

Contributions are licensed under [Apache-2.0](LICENSE). Include your Developer Certificate of Origin sign-off in your commit or PR.
