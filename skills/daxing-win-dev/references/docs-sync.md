# 本地开发文档与资料库

将源码中的手册或 Markdown 通过工作台「开发文档 → 导入 / 导出本地资料」导入资料库，或在设置与更新的提交发布页生成合并手册。资料库独立持久保存，可创建、编辑、搜索和导出 ZIP；合并源码手册不会覆盖本地编辑。

`tools/docs_sync.py scan|merge|diff` 可用于比较人工导出的 Markdown 与源码文档。执行回写之前核对差异，避免覆盖本地独立资料。

完整数据布局和兼容说明见仓库 `docs/local-library.md`。独立业务服务见 `docs/business-service.md`。
