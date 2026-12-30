# 大星插件开发 Skill · Daxing Plugin Skill

[工作台源码 / Source](https://github.com/liulei0920a-eng/daxing-workbench) · [Gitee](https://gitee.com/ldaxing/daxing-workbench) · [插件社区 / Community](https://github.com/liulei0920a-eng/workbench-market)

[下载 ZIP / Download](https://raw.githubusercontent.com/liulei0920a-eng/daxing-workbench/plugin-skill/daxing-plugin-dev.zip) · [Gitee 镜像 / Mirror](https://gitee.com/ldaxing/daxing-workbench/raw/plugin-skill/daxing-plugin-dev.zip) · [SKILL.md](SKILL.md)

导入 ZIP 或将其解压至独立的 daxing-plugin-dev 目录。对有网络和本机文件权限的 Agent 说「帮我更新这个 Skill 到最新版并读取」。更新只修改当前 Skill，无需更新工作台。通用包不携带个人路径。

Import the ZIP or extract it into a dedicated daxing-plugin-dev directory. Ask your agent to update this Skill and read it. With network access and permission to write the installed files, the agent can run the following command in that directory.

```sh
python3 update_skill.py --latest --read
```

校验器使用发布公钥验证签名，逐项检查 SHA-256。保留旧版引导脚本以便从单文件升级。
The updater verifies the signed manifest and file hashes. Historical bootstrap scripts support standalone documents.
