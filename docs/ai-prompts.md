# AI 提示词模板层

不用改代码，写一份 JSON 就能给前端加一个 AI 小工具。模板由 `PromptTemplateStore` 加载，
执行由 `AiWorkflow` 编排，走现有 `ai-workflow` 长任务与 `job.*` 事件。

## 放在哪

按以下顺序加载，同 `id` 后者覆盖前者：

1. 代码内置示例（`translate` / `poster`）；
2. 程序目录 `prompts/*.json`（随包分发时用，仓库里是 `src/DxCore/Ai/prompts/`）；
3. 数据目录 `<AppDir>/prompts/*.json`（用户自定义，优先级最高）。

数据目录不存在会自动创建，首次使用会把内置示例落盘一份，直接改这些文件即可。
也可以调 `ai.prompt.save` 让内核写文件并立即重新加载（写完不用重启）。

## 模板格式

```json
{
  "id": "translate",
  "name": "文本翻译",
  "description": "给用户看的说明",
  "kind": "chat",
  "model": "",
  "temperature": 0.3,
  "system": "只输出译文，不要解释",
  "prompt": "把下面的文字翻译成{{target}}：\n\n{{text}}",
  "variables": [
    { "name": "text", "label": "待翻译文字", "default": "", "required": true },
    { "name": "target", "label": "目标语言", "default": "英文", "required": false }
  ],
  "output": ""
}
```

- `kind`：`chat` / `image` / `video` / `audio`；`model` 留空表示用配置里的同类型模型。
- `{{变量}}` 在 `prompt`、`system`、`model` 里都会替换；必填变量没值会在起任务前报错。
- `image` / `video` / `audio` 额外认这些变量名：`size`、`n`、`negative_prompt`、
  `image`（参考图本地路径）、`duration`、`resolution`、`voice`、`format`。
- `output` 是输出目录下的子目录名（如 `海报`），不接受绝对路径和 `..`。

## RPC

| 方法 | 入参 | 返回 |
| --- | --- | --- |
| `ai.prompt.list` | — | `{ templates: [{id,name,description,kind,model,variables}], total, dir }` |
| `ai.prompt.get` | `{ id }` | 模板完整对象 |
| `ai.prompt.save` | `{ template: {...} }` | 保存后的模板对象 |
| `ai.prompt.run` | `{ id, variables: {...}, output_dir? }` | `{ job, name, template }` |

`ai.prompt.run` 起 `ai-workflow` 任务：对话每段 delta 发 `ai.delta`，
完成后 `job.done.result` 含 `text` / `files` / `template` / `name` / `kind` / `model`；
取消走 `job.cancel`，媒体任务的中间状态走 `job.progress`（`ai.balance` 事件同样会发）。

## 示例

```jsonc
// 请求
{ "method": "ai.prompt.run",
  "params": { "id": "translate", "variables": { "text": "你好", "target": "英文" } } }
```

海报模板把 `topic` 换成主题即可，`files` 返回本地图片路径，可用 `ai.openResult` 打开。
