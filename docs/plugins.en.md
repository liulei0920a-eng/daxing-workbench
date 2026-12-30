# Developing plugins for Daxing Workbench

[简体中文](plugins.md) · [Home](../README.en.md) · [Plugin community](https://github.com/liulei0920a-eng/workbench-market)

## Choose the smallest suitable plugin

| Type | Use it for | Distribution |
| --- | --- | --- |
| API 1 | Text checks, character counts, price quotes, selected image metadata | Local or community |
| API 2 | Forms, field validation and numeric calculations | Local or community |
| API 3 | Optional fields, dates, tables, text templates, rows and conditional results | Local |
| Native .NET | Dedicated integrations, worker processes or custom Avalonia controls | Trusted local installation |

Community packages cannot request arbitrary commands, scripts, unrestricted RPCs or native code. Native modules and UI assemblies may have full application permissions. Inspect the code and obtain explicit approval before installing one. Never put credentials in a manifest.

## Build and preview a local tool

1. From **Workspace** or **Plugin marketplace**, choose **Developer Skill**. Download the ZIP for the offline scripts, examples and runtime libraries, or download SKILL.md for instructions alone.
2. In a client with Skill import, select the ZIP or its extracted directory. In Codex, put the extracted files directly under `.agents/skills/daxing-plugin-dev/`. The [Skill](../skills/daxing-plugin-dev/SKILL.md) includes the bilingual delivery rules. Download the [generic ZIP](https://raw.githubusercontent.com/liulei0920a-eng/daxing-workbench/plugin-skill/daxing-plugin-dev.zip). Ask your agent to “update this Skill to the latest version and read it”. Run `python3 update_skill.py --latest --read` in the extracted directory. This verifies the signed download and preserves local paths. Use `--zip` offline.
3. Open the marketplace developer center. Paste the [profit template](../market/templates/profit.json), validate and preview. With a sale price of 100, costs of 60, 2 and 8, and a fee of 5%, expect a fee of 5, profit of 25 and margin of 25%. Set the price to zero and check the division error. Restore the example before installing.
4. Review permissions and install locally. The tool appears in the workspace. Pin it to the sidebar or drag its card to change the order. To remove it, open the installed list and uninstall. Check saved records separately if you also want to erase your data.

Run these commands from the desktop repository to check structure and sample calculations. They do not install a plugin.

```sh
python3 skills/daxing-plugin-dev/validate_plugin.py market/templates/profit.json --strict-ui
python3 market/registry.py validate --file market/templates/title.json
python3 market/registry.py capabilities
```

## Bilingual release checklist

Every new or updated plugin must include **Simplified Chinese (zh-CN) and English (en)** with identical functionality, permissions and version. Use one stable plugin ID.

- Cover the marketplace name, description, fields, buttons, empty states, errors, permission prompts and confirmation messages. Leave user input, paths, RPC names, code keys and formulas intact.
- Supply linked README.md and README.en.md files or complete Chinese and English sections. Explain installation, permissions, data flow, normal and failing examples, troubleshooting and removal. Attach both versions or links to a JSON-only PR.
- Current declarative manifests have single-string labels. Use short bilingual labels such as “毛利 / Margin”. Do not invent locale properties. Run the strict UI check. Native UI plugins should use paired resources, read CurrentUICulture when opening and provide a switch as needed. Independent workers do not receive live language changes automatically.
- In both languages test valid, empty and invalid inputs, narrow windows and light and dark themes. Switching must retain edits and produce the same calculation. Record actual results and any untested cases.

## Submit for publication

Export a sanitized proposal from your personal plugin. In a fork of [workbench-market](https://github.com/liulei0920a-eng/workbench-market), place it in community/&lt;id&gt;.json. The first part of the ID must be your lowercase GitHub login. Increment x.y.z for updates, keep the author stable and use a new ID for an API change. Follow the [submission guide](https://github.com/liulei0920a-eng/workbench-market/blob/main/README.en.md).

The PR must change only your ordinary JSON files. Include bilingual usage notes, synthetic inputs, expected outputs and the permissions you need. Maintainers review and sign approved catalogs separately. Merging a PR alone does not install anything on users’ machines.
