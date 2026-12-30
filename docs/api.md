# RPC 接口清单

> 本文件由 `python tools/gen_api_doc.py` 自动生成，请勿手改。
> 生成时间：2026-12-30 10:06　协议版本：1

共 **188** 个方法，其中已契约化 **188** 个（100%）。

**两种写法**：

- `契约`：入参/出参是 DTO，走 `RpcContracts.Map.Handle<TReq,TRes>`，字段在本文档里有完整定义，缺必填参数会被自动拦成 `invalid_arg`。
- `untyped`：老的 `RpcHost.Method` 写法，参数从 `JsonObject` 手取，结构只能读源码。迁移一个方法就把 `untyped` 变成 `契约`。

## 模块概览

| 模块 | 方法数 | 已契约化 |
| --- | --- | --- |
| `ai` | 15 | 15 |
| `business` | 17 | 17 |
| `checkin` | 4 | 4 |
| `cloud` | 9 | 9 |
| `config` | 12 | 12 |
| `files` | 2 | 2 |
| `gallery` | 20 | 20 |
| `imagebatch` | 2 | 2 |
| `job` | 2 | 2 |
| `library` | 10 | 10 |
| `log` | 2 | 2 |
| `market` | 2 | 2 |
| `plugin` | 15 | 15 |
| `release` | 10 | 10 |
| `schedule` | 7 | 7 |
| `shop` | 8 | 8 |
| `storage` | 3 | 3 |
| `sys` | 8 | 8 |
| `task` | 6 | 6 |
| `toolbox` | 14 | 14 |
| `update` | 14 | 14 |
| `xiumi` | 6 | 6 |

## 方法清单

### ai

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `ai.balance` | 契约 | EmptyRequest | JobStartedResponse |
| `ai.capabilities` | 契约 | EmptyRequest | JobStartedResponse |
| `ai.chat` | 契约 | AiChatRequest | JobStartedResponse |
| `ai.feedback` | 契约 | AiFeedbackRequest | JobStartedResponse |
| `ai.generate` | 契约 | AiGenerateRequest | JobStartedResponse |
| `ai.get` | 契约 | EmptyRequest | AiGetResponse |
| `ai.models` | 契约 | AiModelsRequest | JobStartedResponse |
| `ai.openDir` | 契约 | AiPathRequest | JsonObject |
| `ai.openResult` | 契约 | AiPathRequest | JsonObject |
| `ai.prompt.get` | 契约 | AiPromptIdRequest | JsonObject |
| `ai.prompt.list` | 契约 | EmptyRequest | JsonObject |
| `ai.prompt.run` | 契约 | AiPromptRunRequest | JobStartedResponse |
| `ai.prompt.save` | 契约 | AiPromptSaveRequest | JsonObject |
| `ai.save` | 契约 | AiSaveRequest | AiGetResponse |
| `ai.test` | 契约 | EmptyRequest | JobStartedResponse |

### business

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `business.addForTool` | 契约 | ToolAddProduct | BusinessProduct |
| `business.backupConfig` | 契约 | ConfigBackupUploadRequest | JobStartedResponse |
| `business.configBackups` | 契约 | ConfigBackupListRequest | JobStartedResponse |
| `business.configure` | 契约 | BusinessConfigureRequest | BusinessSettings |
| `business.detach` | 契约 | EmptyRequest | BusinessSettings |
| `business.disconnect` | 契约 | EmptyRequest | BusinessSettings |
| `business.get` | 契约 | EmptyRequest | BusinessSettings |
| `business.localData` | 契约 | EmptyRequest | BusinessLocalDataList |
| `business.lookupForTool` | 契约 | ToolLookup | ToolProduct |
| `business.previewConfigBackup` | 契约 | ConfigBackupRestoreRequest | JobStartedResponse |
| `business.products` | 契约 | BusinessProductListRequest | BusinessProductList |
| `business.resolveConflict` | 契约 | BusinessResolveConflictRequest | JobStartedResponse |
| `business.restoreConfig` | 契约 | ConfigBackupRestoreRequest | JobStartedResponse |
| `business.saveLocalData` | 契约 | BusinessLocalDataSaveRequest | BusinessLocalDataSaveResult |
| `business.saveProduct` | 契约 | BusinessSaveProductRequest | BusinessProduct |
| `business.sync` | 契约 | EmptyRequest | JobStartedResponse |
| `business.test` | 契约 | EmptyRequest | JobStartedResponse |

### checkin

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `checkin.get` | 契约 | EmptyRequest | CheckinViewResponse |
| `checkin.remind` | 契约 | EmptyRequest | JsonObject |
| `checkin.run` | 契约 | CheckinRunRequest | JobStartedResponse |
| `checkin.save` | 契约 | CheckinSaveRequest | CheckinViewResponse |

### cloud

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `cloud.addImage` | 契约 | LibraryAddImageRequest | LibraryItem |
| `cloud.document` | 契约 | LibraryIdRequest | LocalDocumentView |
| `cloud.exportLibrary` | 契约 | LibraryPathRequest | JobStartedResponse |
| `cloud.importAttachment` | 契约 | LibraryPathRequest | LibraryItem |
| `cloud.importLibrary` | 契约 | LibraryPathRequest | JobStartedResponse |
| `cloud.importMarkdown` | 契约 | LibraryPathRequest | LibraryItem |
| `cloud.library` | 契约 | LibrarySearchRequest | LibraryList |
| `cloud.saveAssetNote` | 契约 | LibrarySaveAssetRequest | LibraryItem |
| `cloud.saveDocument` | 契约 | LibrarySaveDocumentRequest | LibraryItem |

### config

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `config.export` | 契约 | ConfigExportRequest | JsonObject |
| `config.get` | 契约 | EmptyRequest | ConfigValueResponse |
| `config.import` | 契约 | ConfigImportRequest | JsonObject |
| `config.migrate` | 契约 | ConfigMigrateQuery | ConfigMigrateResult |
| `config.migrateStorage` | 契约 | ConfigStorageQuery | ConfigStorageResult |
| `config.previewImport` | 契约 | ConfigImportRequest | JsonObject |
| `config.rollbackStorage` | 契约 | ConfigStorageQuery | ConfigStorageResult |
| `config.save` | 契约 | ConfigSaveRequest | ConfigValueResponse |
| `config.schema` | 契约 | ConfigSchemaQuery | ConfigSchemaResult |
| `config.shards` | 契约 | EmptyRequest | ConfigShardStatusDto |
| `config.storageInfo` | 契约 | EmptyRequest | ConfigStorageInfo |
| `config.validate` | 契约 | EmptyRequest | ConfigValidateResult |

### files

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `files.migrate` | 契约 | FileMigrateRequest | JobStartedResponse |
| `files.preview` | 契约 | FileMigrateRequest | JsonObject |

### gallery

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `gallery.addRoot` | 契约 | GalleryRootRequest | JsonObject |
| `gallery.aiEdit` | 契约 | GalleryAiEditRequest | JobStartedResponse |
| `gallery.copy` | 契约 | GalleryPathRequest | JsonObject |
| `gallery.delete` | 契约 | GalleryDeleteRequest | JsonObject |
| `gallery.deleteWorkspace` | 契约 | GalleryWorkspaceRequest | GalleryWorkspaceList |
| `gallery.get` | 契约 | EmptyRequest | JsonObject |
| `gallery.images` | 契约 | GalleryImagesRequest | JsonObject |
| `gallery.import` | 契约 | GalleryImportRequest | JsonObject |
| `gallery.importFolder` | 契约 | GalleryImportFolderRequest | JsonObject |
| `gallery.info` | 契约 | GalleryPathRequest | JsonObject |
| `gallery.moveWorkspace` | 契约 | GalleryWorkspaceMoveRequest | GalleryWorkspaceList |
| `gallery.note` | 契约 | GalleryNoteRequest | JsonObject |
| `gallery.removeRoot` | 契约 | GalleryRootRequest | JsonObject |
| `gallery.rename` | 契约 | GalleryRenameRequest | JsonObject |
| `gallery.saveAs` | 契约 | GallerySaveAsRequest | JsonObject |
| `gallery.saveWorkspace` | 契约 | GalleryWorkspaceSaveRequest | GalleryWorkspace |
| `gallery.setAi` | 契约 | GallerySetAiRequest | JsonObject |
| `gallery.setUi` | 契约 | GallerySetUiRequest | JsonObject |
| `gallery.tree` | 契约 | GalleryTreeRequest | JsonObject |
| `gallery.workspaces` | 契约 | EmptyRequest | GalleryWorkspaceList |

### imagebatch

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `imagebatch.preview` | 契约 | ImageBatchPreviewRequest | JobStartedResponse |
| `imagebatch.run` | 契约 | ImageBatchRunRequest | JobStartedResponse |

### job

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `job.cancel` | 契约 | JobCancelRequest | JobCancelledResponse |
| `job.list` | 契约 | EmptyRequest | JobListResponse |

### library

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `library.addImage` | 契约 | LibraryAddImageRequest | LibraryItem |
| `library.document` | 契约 | LibraryIdRequest | LocalDocumentView |
| `library.exportLibrary` | 契约 | LibraryPathRequest | JobStartedResponse |
| `library.importAttachment` | 契约 | LibraryPathRequest | LibraryItem |
| `library.importLibrary` | 契约 | LibraryPathRequest | JobStartedResponse |
| `library.importMarkdown` | 契约 | LibraryPathRequest | LibraryItem |
| `library.info` | 契约 | EmptyRequest | LibraryInfo |
| `library.list` | 契约 | LibrarySearchRequest | LibraryList |
| `library.saveAssetNote` | 契约 | LibrarySaveAssetRequest | LibraryItem |
| `library.saveDocument` | 契约 | LibrarySaveDocumentRequest | LibraryItem |

### log

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `log.clear` | 契约 | EmptyRequest | JsonObject |
| `log.tail` | 契约 | LogTailRequest | JsonObject |

### market

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `market.list` | 契约 | EmptyRequest | MarketView |
| `market.refresh` | 契约 | MarketSource | JobStartedResponse |

### plugin

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `plugin.aiModels` | 契约 | AiSetupModelsRequest | JobStartedResponse |
| `plugin.apply` | 契约 | MarketRequest | JobStartedResponse |
| `plugin.exportLocal` | 契约 | ToolRef | PluginDocument |
| `plugin.importLocal` | 契约 | DraftRequest | JobStartedResponse |
| `plugin.importLocalNative` | 契约 | LocalNativeImportRequest | LocalNativeImportResult |
| `plugin.inspectLocal` | 契约 | DraftRequest | DraftPlan |
| `plugin.inspectLocalNative` | 契约 | LocalNativeInspectRequest | LocalNativeInspectResult |
| `plugin.inspectNative` | 契约 | NativeRequest | MarketPlan |
| `plugin.invoke` | 契约 | InvokeRequest | JobStartedResponse |
| `plugin.pages` | 契约 | EmptyRequest | PluginPageListResult |
| `plugin.plan` | 契约 | MarketRequest | MarketPlan |
| `plugin.previewLocal` | 契约 | DraftRequest | JobStartedResponse |
| `plugin.records` | 契约 | RecordRequest | JobStartedResponse |
| `plugin.stageNative` | 契约 | NativeRequest | JobStartedResponse |
| `plugin.uiList` | 契约 | EmptyRequest | PluginUiListResult |

### release

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `release.build` | 契约 | ReleaseBuildRequest | JobStartedResponse |
| `release.detect` | 契约 | EmptyRequest | JsonObject |
| `release.info` | 契约 | EmptyRequest | ReleaseInfoResponse |
| `release.pull` | 契约 | ReleasePullRequest | JobStartedResponse |
| `release.saveSource` | 契约 | ReleaseSourceRequest | JsonObject |
| `release.saveToken` | 契约 | ReleaseTokenRequest | JsonObject |
| `release.saveVersion` | 契约 | ReleaseVersionRequest | JsonObject |
| `release.skills` | 契约 | ReleaseSkillsRequest | JsonObject |
| `release.skillsDir` | 契约 | ReleaseSourceRequest | JsonObject |
| `release.upload` | 契约 | ReleaseUploadRequest | JobStartedResponse |

### schedule

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `schedule.create` | 契约 | ScheduleCreateRequest | ScheduleTaskDto |
| `schedule.delete` | 契约 | ScheduleDeleteRequest | ScheduleDeleteResult |
| `schedule.get` | 契约 | ScheduleGetRequest | ScheduleTaskDto |
| `schedule.list` | 契约 | ScheduleListRequest | ScheduleListResult |
| `schedule.methods` | 契约 | EmptyRequest | ScheduleMethodListResult |
| `schedule.run` | 契约 | ScheduleRunRequest | ScheduleTaskDto |
| `schedule.update` | 契约 | ScheduleUpdateRequest | ScheduleTaskDto |

### shop

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `shop.get` | 契约 | EmptyRequest | ShopViewResponse |
| `shop.manualLogin` | 契约 | EmptyRequest | JobStartedResponse |
| `shop.openDebug` | 契约 | EmptyRequest | PathOpenedResponse |
| `shop.openOutput` | 契约 | EmptyRequest | PathOpenedResponse |
| `shop.probe` | 契约 | ShopProbeRequest | JobStartedResponse |
| `shop.run` | 契约 | EmptyRequest | JobStartedResponse |
| `shop.save` | 契约 | ShopSaveRequest | ShopViewResponse |
| `shop.stop` | 契约 | EmptyRequest | OkResponse |

### storage

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `storage.clearCache` | 契约 | EmptyRequest | JsonObject |
| `storage.info` | 契约 | EmptyRequest | StorageInfoResponse |
| `storage.move` | 契约 | StorageMoveRequest | JobStartedResponse |

### sys

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `sys.openPath` | 契约 | SysPathRequest | JsonObject |
| `sys.paths` | 契约 | EmptyRequest | JsonObject |
| `sys.ping` | 契约 | EmptyRequest | JsonObject |
| `sys.plugins` | 契约 | EmptyRequest | PluginListResult |
| `sys.reveal` | 契约 | SysPathRequest | JsonObject |
| `sys.schema` | 契约 | SchemaQuery | SchemaResult |
| `sys.shutdown` | 契约 | EmptyRequest | JsonObject |
| `sys.version` | 契约 | EmptyRequest | JsonObject |

### task

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `task.cancel` | 契约 | TaskCancelRequest | TaskOk |
| `task.clear` | 契约 | EmptyRequest | TaskClearResult |
| `task.detail` | 契约 | TaskJobRequest | JobHistoryEntry |
| `task.history` | 契约 | EmptyRequest | TaskHistoryResult |
| `task.list` | 契约 | EmptyRequest | TaskListResult |
| `task.snapshot` | 契约 | TaskJobRequest | JobSnapshot |

### toolbox

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `toolbox.banfangExport` | 契约 | ToolboxPathRequest | JsonObject |
| `toolbox.banfangScan` | 契约 | ToolboxScanRequest | JobStartedResponse |
| `toolbox.banfangStop` | 契约 | EmptyRequest | JobStartedResponse |
| `toolbox.close` | 契约 | EmptyRequest | JsonObject |
| `toolbox.exportRedeem` | 契约 | ToolboxPathRequest | JsonObject |
| `toolbox.get` | 契约 | EmptyRequest | JsonObject |
| `toolbox.importTable` | 契约 | ToolboxPathRequest | JsonObject |
| `toolbox.open` | 契约 | ToolboxOpenRequest | JobStartedResponse |
| `toolbox.save` | 契约 | ToolboxSaveRequest | JsonObject |
| `toolbox.start` | 契约 | ToolboxStartRequest | JobStartedResponse |
| `toolbox.status` | 契约 | EmptyRequest | JsonObject |
| `toolbox.test` | 契约 | ToolboxTestRequest | JobStartedResponse |
| `toolbox.xianyuExport` | 契约 | ToolboxPathRequest | JsonObject |
| `toolbox.xianyuScan` | 契约 | EmptyRequest | JobStartedResponse |

### update

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `update.check` | 契约 | UpdateCheckRequest | JobStartedResponse |
| `update.clearCache` | 契约 | EmptyRequest | JsonObject |
| `update.download` | 契约 | UpdateDownloadRequest | JobStartedResponse |
| `update.envCheck` | 契约 | UpdateCheckRequest | JsonObject |
| `update.envDownload` | 契约 | EnvDownloadRequest | JobStartedResponse |
| `update.envInfo` | 契约 | EmptyRequest | UpdateEnvInfoResponse |
| `update.envInstall` | 契约 | EnvInstallRequest | JsonObject |
| `update.info` | 契约 | EmptyRequest | UpdateInfoResponse |
| `update.install` | 契约 | UpdateInstallRequest | JsonObject |
| `update.openRelease` | 契约 | EmptyRequest | JsonObject |
| `update.openTokenPage` | 契约 | EmptyRequest | JsonObject |
| `update.save` | 契约 | UpdateSaveRequest | UpdateInfoResponse |
| `update.skip` | 契约 | UpdateSkipRequest | JsonObject |
| `update.state` | 契约 | EmptyRequest | UpdateStateResponse |

### xiumi

| 方法 | 契约 | 请求 | 响应 |
| --- | --- | --- | --- |
| `xiumi.export` | 契约 | XiumiTransferRequest | XiumiExportResult |
| `xiumi.get` | 契约 | EmptyRequest | XiumiSettings |
| `xiumi.import` | 契约 | XiumiTransferRequest | XiumiSettings |
| `xiumi.previewImport` | 契约 | XiumiTransferRequest | XiumiImportPreview |
| `xiumi.run` | 契约 | XiumiRequest | JobStartedResponse |
| `xiumi.save` | 契约 | XiumiSaveRequest | XiumiSettings |

## 契约化方法详情

### `ai.balance`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `ai.capabilities`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `ai.chat`

请求 `AiChatRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `messages` | untyped[] | 可选 |
| `model` | string | 可选 |
| `temperature` | number | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `ai.feedback`

请求 `AiFeedbackRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `question` | string | 必填 |
| `kind` | string | 可选 |
| `endpoint` | string | 可选 |
| `context` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `ai.generate`

请求 `AiGenerateRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `kind` | string | 可选 |
| `model` | string | 可选 |
| `outputDir` | string | 可选 |
| `prompt` | string | 可选 |
| `size` | string | 可选 |
| `n` | integer | 可选 |
| `negative` | string | 可选 |
| `ref` | string | 可选 |
| `duration` | number | 可选 |
| `resolution` | string | 可选 |
| `text` | string | 可选 |
| `voice` | string | 可选 |
| `format` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `ai.get`

请求：无参数

响应 `AiGetResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `base` | string | 可选 |
| `key_set` | boolean | 可选 |
| `output_dir` | string | 可选 |
| `system_prompt` | string | 可选 |
| `temperature` | number | 可选 |
| `chat_model` | string | 可选 |
| `image_model` | string | 可选 |
| `video_model` | string | 可选 |
| `audio_model` | string | 可选 |
| `models` | AiModelInfoDto[] | 可选 |
| `balance_text` | string | 可选 |
| `default_out` | string | 可选 |
| `galleries` | AiGalleryNamesDto | 可选 |

### `ai.models`

请求 `AiModelsRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `kind` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `ai.openDir`

请求 `AiPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |

响应：`JsonObject`

### `ai.openResult`

请求 `AiPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |

响应：`JsonObject`

### `ai.prompt.get`

请求 `AiPromptIdRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 可选 |

响应：`JsonObject`

### `ai.prompt.list`

请求：无参数

响应：`JsonObject`

### `ai.prompt.run`

请求 `AiPromptRunRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 可选 |
| `variables` | JsonObject | 可选 |
| `outputDir` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `ai.prompt.save`

请求 `AiPromptSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `template` | JsonObject | 可选 |

响应：`JsonObject`

### `ai.save`

请求 `AiSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `base` | string | 可选 |
| `key` | string | 可选 |
| `outputDir` | string | 可选 |
| `systemPrompt` | string | 可选 |
| `temperature` | number | 可选 |
| `chatModel` | string | 可选 |
| `imageModel` | string | 可选 |
| `videoModel` | string | 可选 |
| `audioModel` | string | 可选 |

响应 `AiGetResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `base` | string | 可选 |
| `key_set` | boolean | 可选 |
| `output_dir` | string | 可选 |
| `system_prompt` | string | 可选 |
| `temperature` | number | 可选 |
| `chat_model` | string | 可选 |
| `image_model` | string | 可选 |
| `video_model` | string | 可选 |
| `audio_model` | string | 可选 |
| `models` | AiModelInfoDto[] | 可选 |
| `balance_text` | string | 可选 |
| `default_out` | string | 可选 |
| `galleries` | AiGalleryNamesDto | 可选 |

### `ai.test`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `business.addForTool`

请求 `ToolAddProduct`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `digest` | string | 必填 |
| `code` | string | 必填 |
| `name` | string | 必填 |

响应 `BusinessProduct`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `code` | string | 必填 |
| `name` | string | 必填 |
| `archived` | boolean | 必填 |
| `revision` | string | 必填 |

### `business.backupConfig`

请求 `ConfigBackupUploadRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `password` | string | 必填 |
| `plugins` | boolean | 可选 |
| `layout` | boolean | 可选 |
| `records` | boolean | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `business.configBackups`

请求 `ConfigBackupListRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `offset` | integer | 可选 |
| `limit` | integer | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `business.configure`

请求 `BusinessConfigureRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `host` | string | 必填 |
| `port` | integer | 必填 |
| `database` | string | 必填 |
| `username` | string | 必填 |
| `tls` | string | 必填 |
| `password` | string | 可选 |

响应 `BusinessSettings`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `host` | string | 必填 |
| `port` | integer | 必填 |
| `database` | string | 必填 |
| `username` | string | 必填 |
| `tls` | string | 必填 |
| `passwordSet` | boolean | 必填 |
| `localPath` | string | 必填 |
| `boundInstance` | string | 必填 |
| `lastSync` | string | 必填 |
| `localRecords` | integer | 必填 |
| `pending` | integer | 必填 |
| `localDatasets` | integer | 可选 |

### `business.detach`

请求：无参数

响应 `BusinessSettings`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `host` | string | 必填 |
| `port` | integer | 必填 |
| `database` | string | 必填 |
| `username` | string | 必填 |
| `tls` | string | 必填 |
| `passwordSet` | boolean | 必填 |
| `localPath` | string | 必填 |
| `boundInstance` | string | 必填 |
| `lastSync` | string | 必填 |
| `localRecords` | integer | 必填 |
| `pending` | integer | 必填 |
| `localDatasets` | integer | 可选 |

### `business.disconnect`

请求：无参数

响应 `BusinessSettings`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `host` | string | 必填 |
| `port` | integer | 必填 |
| `database` | string | 必填 |
| `username` | string | 必填 |
| `tls` | string | 必填 |
| `passwordSet` | boolean | 必填 |
| `localPath` | string | 必填 |
| `boundInstance` | string | 必填 |
| `lastSync` | string | 必填 |
| `localRecords` | integer | 必填 |
| `pending` | integer | 必填 |
| `localDatasets` | integer | 可选 |

### `business.get`

请求：无参数

响应 `BusinessSettings`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `host` | string | 必填 |
| `port` | integer | 必填 |
| `database` | string | 必填 |
| `username` | string | 必填 |
| `tls` | string | 必填 |
| `passwordSet` | boolean | 必填 |
| `localPath` | string | 必填 |
| `boundInstance` | string | 必填 |
| `lastSync` | string | 必填 |
| `localRecords` | integer | 必填 |
| `pending` | integer | 必填 |
| `localDatasets` | integer | 可选 |

### `business.localData`

请求：无参数

响应 `BusinessLocalDataList`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `items` | BusinessLocalDatasetInfo[] | 必填 |
| `total` | integer | 必填 |
| `saved` | integer | 必填 |
| `pending` | integer | 必填 |
| `summary` | string | 必填 |

### `business.lookupForTool`

请求 `ToolLookup`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `digest` | string | 必填 |
| `code` | string | 必填 |
| `includeCost` | boolean | 可选 |

响应 `ToolProduct`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `product` | string | 必填 |
| `sku` | string | 必填 |
| `currency` | string | 可选 |
| `cost` | number | 可选 |
| `shipping` | number | 可选 |
| `packing` | number | 可选 |

### `business.previewConfigBackup`

请求 `ConfigBackupRestoreRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `password` | string | 必填 |
| `fixPaths` | boolean | 可选 |
| `plugins` | boolean | 可选 |
| `layout` | boolean | 可选 |
| `records` | boolean | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `business.products`

请求 `BusinessProductListRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `query` | string | 可选 |
| `offset` | integer | 可选 |
| `limit` | integer | 可选 |

响应 `BusinessProductList`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `items` | BusinessProduct[] | 必填 |
| `total` | integer | 必填 |

### `business.resolveConflict`

请求 `BusinessResolveConflictRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `entity` | string | 必填 |
| `id` | string | 必填 |
| `localToken` | string | 必填 |
| `remoteToken` | string | 必填 |
| `choice` | string | 必填 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `business.restoreConfig`

请求 `ConfigBackupRestoreRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `password` | string | 必填 |
| `fixPaths` | boolean | 可选 |
| `plugins` | boolean | 可选 |
| `layout` | boolean | 可选 |
| `records` | boolean | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `business.saveLocalData`

请求 `BusinessLocalDataSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `key` | string | 可选 |
| `allowSensitive` | boolean | 可选 |

响应 `BusinessLocalDataSaveResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `saved` | integer | 必填 |
| `skipped` | integer | 必填 |
| `failed` | integer | 必填 |
| `pending` | integer | 必填 |
| `message` | string | 必填 |
| `skippedSensitive` | integer | 可选 |

### `business.saveProduct`

请求 `BusinessSaveProductRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `code` | string | 必填 |
| `name` | string | 必填 |
| `archived` | boolean | 可选 |
| `id` | string | 可选 |
| `expectedRevision` | string | 可选 |

响应 `BusinessProduct`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `code` | string | 必填 |
| `name` | string | 必填 |
| `archived` | boolean | 必填 |
| `revision` | string | 必填 |

### `business.sync`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `business.test`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `checkin.get`

请求：无参数

响应 `CheckinViewResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `settings` | CheckinSettingsDto | 必填 |
| `accounts` | CheckinAccountDto[] | 必填 |
| `schedule` | string | 必填 |
| `state` | JsonObject | 必填 |
| `ocr_ok` | boolean | 必填 |
| `ocr_installing` | boolean | 必填 |
| `log_path` | string | 必填 |
| `data_dir` | string | 必填 |
| `ok` | boolean | 可选 |
| `message` | string | 可选 |

### `checkin.remind`

请求：无参数

响应：`JsonObject`

### `checkin.run`

请求 `CheckinRunRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `headless` | boolean | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `checkin.save`

请求 `CheckinSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `settings` | JsonNode | 可选 |
| `accounts` | JsonNode | 可选 |

响应 `CheckinViewResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `settings` | CheckinSettingsDto | 必填 |
| `accounts` | CheckinAccountDto[] | 必填 |
| `schedule` | string | 必填 |
| `state` | JsonObject | 必填 |
| `ocr_ok` | boolean | 必填 |
| `ocr_installing` | boolean | 必填 |
| `log_path` | string | 必填 |
| `data_dir` | string | 必填 |
| `ok` | boolean | 可选 |
| `message` | string | 可选 |

### `cloud.addImage`

请求 `LibraryAddImageRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |
| `title` | string | 可选 |
| `note` | string | 可选 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `cloud.document`

请求 `LibraryIdRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |

响应 `LocalDocumentView`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `item` | LibraryItem | 必填 |
| `filePath` | string | 必填 |
| `files` | LibraryFile[] | 必填 |

### `cloud.exportLibrary`

请求 `LibraryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `cloud.importAttachment`

请求 `LibraryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `cloud.importLibrary`

请求 `LibraryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `cloud.importMarkdown`

请求 `LibraryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `cloud.library`

请求 `LibrarySearchRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `query` | string | 可选 |
| `kind` | string | 可选 |

响应 `LibraryList`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `items` | LibraryItem[] | 必填 |

### `cloud.saveAssetNote`

请求 `LibrarySaveAssetRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `title` | string | 必填 |
| `note` | string | 必填 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `cloud.saveDocument`

请求 `LibrarySaveDocumentRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 可选 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 可选 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `config.export`

请求 `ConfigExportRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |
| `includeSecrets` | boolean | 可选 |

响应：`JsonObject`

### `config.get`

请求：无参数

响应 `ConfigValueResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `config` | JsonObject | 必填 |

### `config.import`

请求 `ConfigImportRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |
| `fixPaths` | boolean | 可选 |

响应：`JsonObject`

### `config.migrate`

请求 `ConfigMigrateQuery`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `dryRun` | boolean | 可选 |

响应 `ConfigMigrateResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `from` | integer | 必填 |
| `to` | integer | 必填 |
| `changed` | boolean | 必填 |
| `dryRun` | boolean | 必填 |
| `steps` | string[] | 必填 |
| `backup` | string | 可选 |
| `config` | JsonObject | 可选 |

### `config.migrateStorage`

请求 `ConfigStorageQuery`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `dryRun` | boolean | 可选 |

响应 `ConfigStorageResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `mode` | string | 必填 |
| `changed` | boolean | 必填 |
| `dryRun` | boolean | 必填 |
| `backup` | string | 必填 |

### `config.previewImport`

请求 `ConfigImportRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |
| `fixPaths` | boolean | 可选 |

响应：`JsonObject`

### `config.rollbackStorage`

请求 `ConfigStorageQuery`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `dryRun` | boolean | 可选 |

响应 `ConfigStorageResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `mode` | string | 必填 |
| `changed` | boolean | 必填 |
| `dryRun` | boolean | 必填 |
| `backup` | string | 必填 |

### `config.save`

请求 `ConfigSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `config` | JsonObject | 可选 |

响应 `ConfigValueResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `config` | JsonObject | 必填 |

### `config.schema`

请求 `ConfigSchemaQuery`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `section` | string | 可选 |

响应 `ConfigSchemaResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `version` | integer | 必填 |
| `count` | integer | 必填 |
| `sections` | ConfigSectionDto[] | 必填 |

### `config.shards`

请求：无参数

响应 `ConfigShardStatusDto`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `dir` | string | 必填 |
| `count` | integer | 必填 |
| `sections` | ConfigShardFileDto[] | 必填 |

### `config.storageInfo`

请求：无参数

响应 `ConfigStorageInfo`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `mode` | string | 必填 |
| `configPath` | string | 必填 |
| `recoveryPath` | string | 必填 |
| `backup` | string | 必填 |

### `config.validate`

请求：无参数

响应 `ConfigValidateResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `ok` | boolean | 必填 |
| `count` | integer | 必填 |
| `problems` | string[] | 必填 |

### `files.migrate`

请求 `FileMigrateRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `source` | string | 可选 |
| `target` | string | 可选 |
| `dryRun` | boolean | 可选 |
| `overwrite` | boolean | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `files.preview`

请求 `FileMigrateRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `source` | string | 可选 |
| `target` | string | 可选 |
| `dryRun` | boolean | 可选 |
| `overwrite` | boolean | 可选 |

响应：`JsonObject`

### `gallery.addRoot`

请求 `GalleryRootRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |
| `workspaceId` | string | 可选 |

响应：`JsonObject`

### `gallery.aiEdit`

请求 `GalleryAiEditRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |
| `prompt` | string | 可选 |
| `model` | string | 可选 |
| `size` | string | 可选 |
| `marks` | untyped[] | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `gallery.copy`

请求 `GalleryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应：`JsonObject`

### `gallery.delete`

请求 `GalleryDeleteRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `paths` | string[] | 可选 |

响应：`JsonObject`

### `gallery.deleteWorkspace`

请求 `GalleryWorkspaceRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `workspaceId` | string | 必填 |

响应 `GalleryWorkspaceList`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `workspaces` | GalleryWorkspace[] | 必填 |

### `gallery.get`

请求：无参数

响应：`JsonObject`

### `gallery.images`

请求 `GalleryImagesRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `folder` | string | 必填 |
| `recursive` | boolean | 可选 |

响应：`JsonObject`

### `gallery.import`

请求 `GalleryImportRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `folder` | string | 必填 |
| `paths` | string[] | 可选 |

响应：`JsonObject`

### `gallery.importFolder`

请求 `GalleryImportFolderRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `folder` | string | 必填 |
| `source` | string | 必填 |

响应：`JsonObject`

### `gallery.info`

请求 `GalleryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应：`JsonObject`

### `gallery.moveWorkspace`

请求 `GalleryWorkspaceMoveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `workspaceId` | string | 必填 |
| `direction` | integer | 必填 |

响应 `GalleryWorkspaceList`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `workspaces` | GalleryWorkspace[] | 必填 |

### `gallery.note`

请求 `GalleryNoteRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |
| `text` | string | 可选 |

响应：`JsonObject`

### `gallery.removeRoot`

请求 `GalleryRootRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |
| `workspaceId` | string | 可选 |

响应：`JsonObject`

### `gallery.rename`

请求 `GalleryRenameRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |
| `name` | string | 必填 |

响应：`JsonObject`

### `gallery.saveAs`

请求 `GallerySaveAsRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |
| `dest` | string | 必填 |

响应：`JsonObject`

### `gallery.saveWorkspace`

请求 `GalleryWorkspaceSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `name` | string | 必填 |
| `paths` | string[] | 必填 |
| `workspaceId` | string | 可选 |

响应 `GalleryWorkspace`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `name` | string | 必填 |
| `paths` | string[] | 必填 |

### `gallery.setAi`

请求 `GallerySetAiRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `model` | string | 可选 |
| `size` | string | 可选 |

响应：`JsonObject`

### `gallery.setUi`

请求 `GallerySetUiRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `thumb` | number | 可选 |

响应：`JsonObject`

### `gallery.tree`

请求 `GalleryTreeRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `workspaceId` | string | 可选 |

响应：`JsonObject`

### `gallery.workspaces`

请求：无参数

响应 `GalleryWorkspaceList`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `workspaces` | GalleryWorkspace[] | 必填 |

### `imagebatch.preview`

请求 `ImageBatchPreviewRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `inputs` | string[] | 必填 |
| `recursive` | boolean | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `imagebatch.run`

请求 `ImageBatchRunRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `inputs` | string[] | 必填 |
| `outputDir` | string | 必填 |
| `recursive` | boolean | 可选 |
| `maxEdge` | integer | 可选 |
| `quality` | integer | 可选 |
| `minQuality` | integer | 可选 |
| `targetKb` | integer | 可选 |
| `skipSmallerKb` | integer | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `job.cancel`

请求 `JobCancelRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 可选 |

响应 `JobCancelledResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `ok` | boolean | 必填 |
| `job` | string | 必填 |

### `job.list`

请求：无参数

响应 `JobListResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `jobs` | JobListEntry[] | 必填 |

### `library.addImage`

请求 `LibraryAddImageRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |
| `title` | string | 可选 |
| `note` | string | 可选 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `library.document`

请求 `LibraryIdRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |

响应 `LocalDocumentView`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `item` | LibraryItem | 必填 |
| `filePath` | string | 必填 |
| `files` | LibraryFile[] | 必填 |

### `library.exportLibrary`

请求 `LibraryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `library.importAttachment`

请求 `LibraryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `library.importLibrary`

请求 `LibraryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `library.importMarkdown`

请求 `LibraryPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `library.info`

请求：无参数

响应 `LibraryInfo`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `libraryDir` | string | 必填 |
| `documentCount` | integer | 必填 |
| `assetCount` | integer | 必填 |

### `library.list`

请求 `LibrarySearchRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `query` | string | 可选 |
| `kind` | string | 可选 |

响应 `LibraryList`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `items` | LibraryItem[] | 必填 |

### `library.saveAssetNote`

请求 `LibrarySaveAssetRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `title` | string | 必填 |
| `note` | string | 必填 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `library.saveDocument`

请求 `LibrarySaveDocumentRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 可选 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 可选 |

响应 `LibraryItem`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `kind` | string | 必填 |
| `title` | string | 必填 |
| `body` | string | 必填 |
| `platform` | string | 必填 |
| `fileHash` | string | 必填 |
| `sourceServer` | string | 必填 |
| `cloudId` | string | 必填 |
| `cloudRevision` | integer | 必填 |
| `localRevision` | integer | 必填 |
| `dirty` | boolean | 必填 |
| `updatedAt` | string | 必填 |
| `originalName` | string | 可选 |
| `mime` | string | 可选 |
| `conflictOf` | string | 可选 |

### `log.clear`

请求：无参数

响应：`JsonObject`

### `log.tail`

请求 `LogTailRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `lines` | integer | 可选 |

响应：`JsonObject`

### `market.list`

请求：无参数

响应 `MarketView`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `items` | MarketItem[] | 必填 |
| `message` | string | 必填 |
| `migration` | boolean | 必填 |
| `safeMode` | boolean | 必填 |
| `revision` | integer | 必填 |
| `expires` | string | 可选 |

### `market.refresh`

请求 `MarketSource`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `location` | string | 必填 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `plugin.aiModels`

请求 `AiSetupModelsRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `key` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `plugin.apply`

请求 `MarketRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `operation` | string | 必填 |
| `digest` | string | 必填 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `plugin.exportLocal`

请求 `ToolRef`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `digest` | string | 必填 |

响应 `PluginDocument`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `json` | string | 必填 |

### `plugin.importLocal`

请求 `DraftRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `json` | string | 必填 |
| `digest` | string | 可选 |
| `text` | string | 可选 |
| `files` | string[] | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `plugin.importLocalNative`

请求 `LocalNativeImportRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |
| `digest` | string | 必填 |
| `confirmed` | boolean | 可选 |

响应 `LocalNativeImportResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `name` | string | 必填 |
| `version` | string | 必填 |
| `permissions` | string[] | 必填 |
| `restartRequired` | boolean | 必填 |
| `message` | string | 必填 |

### `plugin.inspectLocal`

请求 `DraftRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `json` | string | 必填 |
| `digest` | string | 可选 |
| `text` | string | 可选 |
| `files` | string[] | 可选 |

响应 `DraftPlan`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `package` | Package | 必填 |
| `digest` | string | 必填 |
| `summary` | string | 必填 |

### `plugin.inspectLocalNative`

请求 `LocalNativeInspectRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应 `LocalNativeInspectResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `digest` | string | 必填 |
| `name` | string | 必填 |
| `version` | string | 必填 |
| `description` | string | 必填 |
| `assembly` | string | 必填 |
| `permissions` | string[] | 必填 |
| `summary` | string | 必填 |
| `files` | integer | 必填 |
| `trusted` | boolean | 必填 |
| `uiAssembly` | string | 可选 |
| `trust` | string | 可选 |
| `newPermissions` | string[] | 可选 |
| `requiresReconfirmation` | boolean | 可选 |
| `execution` | string | 可选 |

### `plugin.inspectNative`

请求 `NativeRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `location` | string | 必填 |
| `digest` | string | 可选 |

响应 `MarketPlan`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `digest` | string | 必填 |
| `summary` | string | 必填 |

### `plugin.invoke`

请求 `InvokeRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `digest` | string | 必填 |
| `text` | string | 可选 |
| `files` | string[] | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `plugin.pages`

请求：无参数

响应 `PluginPageListResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `pages` | PluginPageViewDto[] | 必填 |
| `count` | integer | 必填 |
| `errors` | string[] | 必填 |

### `plugin.plan`

请求 `MarketRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `operation` | string | 必填 |
| `digest` | string | 必填 |

响应 `MarketPlan`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `digest` | string | 必填 |
| `summary` | string | 必填 |

### `plugin.previewLocal`

请求 `DraftRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `json` | string | 必填 |
| `digest` | string | 可选 |
| `text` | string | 可选 |
| `files` | string[] | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `plugin.records`

请求 `RecordRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `digest` | string | 必填 |
| `operation` | string | 必填 |
| `input` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `plugin.stageNative`

请求 `NativeRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `location` | string | 必填 |
| `digest` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `plugin.uiList`

请求：无参数

响应 `PluginUiListResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `count` | integer | 必填 |
| `plugins` | PluginUiEntry[] | 必填 |

### `release.build`

请求 `ReleaseBuildRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `version` | string | 可选 |
| `build` | string | 可选 |
| `note` | string | 可选 |
| `arch` | string | 可选 |
| `writeVersion` | boolean | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `release.detect`

请求：无参数

响应：`JsonObject`

### `release.info`

请求：无参数

响应 `ReleaseInfoResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `platform` | string | 可选 |
| `platform_text` | string | 可选 |
| `channel` | string | 可选 |
| `channel_text` | string | 可选 |
| `source_dir` | string | 可选 |
| `source_ok` | boolean | 可选 |
| `source_error` | string | 可选 |
| `current_version` | string | 可选 |
| `current_build` | string | 可选 |
| `suggested_version` | string | 可选 |
| `python` | string | 可选 |
| `python_note` | string | 可选 |
| `nsis` | string | 可选 |
| `archives` | string | 可选 |
| `arch` | string | 可选 |
| `token_set` | boolean | 可选 |
| `build_running` | boolean | 可选 |
| `out_dir` | string | 可选 |
| `skills_dir` | string | 可选 |
| `artifacts` | ReleaseArtifactResponse[] | 可选 |
| `app_path` | string | 可选 |

### `release.pull`

请求 `ReleasePullRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `remote` | string | 可选 |
| `branch` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `release.saveSource`

请求 `ReleaseSourceRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `dir` | string | 可选 |

响应：`JsonObject`

### `release.saveToken`

请求 `ReleaseTokenRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `token` | string | 可选 |

响应：`JsonObject`

### `release.saveVersion`

请求 `ReleaseVersionRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `version` | string | 可选 |
| `build` | string | 可选 |
| `note` | string | 可选 |

响应：`JsonObject`

### `release.skills`

请求 `ReleaseSkillsRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `dir` | string | 可选 |
| `target` | string | 可选 |
| `open` | boolean | 可选 |

响应：`JsonObject`

### `release.skillsDir`

请求 `ReleaseSourceRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `dir` | string | 可选 |

响应：`JsonObject`

### `release.upload`

请求 `ReleaseUploadRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `withEnv` | boolean | 可选 |
| `dryRun` | boolean | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `schedule.create`

请求 `ScheduleCreateRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `name` | string | 可选 |
| `method` | string | 可选 |
| `params` | JsonObject | 可选 |
| `frequency` | string | 可选 |
| `time` | string | 可选 |
| `intervalMinutes` | integer | 可选 |
| `runAt` | string | 可选 |
| `enabled` | boolean | 可选 |

响应 `ScheduleTaskDto`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `name` | string | 必填 |
| `method` | string | 必填 |
| `methodLabel` | string | 必填 |
| `params` | JsonObject | 必填 |
| `frequency` | string | 必填 |
| `time` | string | 必填 |
| `intervalMinutes` | integer | 必填 |
| `runAt` | string | 必填 |
| `enabled` | boolean | 必填 |
| `scheduleText` | string | 必填 |
| `nextRun` | string | 必填 |
| `lastRun` | string | 必填 |
| `lastStatus` | string | 必填 |
| `lastError` | string | 必填 |
| `lastResult` | string | 必填 |
| `createdAt` | string | 必填 |
| `updatedAt` | string | 必填 |
| `risk` | string | 可选 |
| `owner` | string | 可选 |

### `schedule.delete`

请求 `ScheduleDeleteRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 可选 |

响应 `ScheduleDeleteResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `ok` | boolean | 必填 |
| `message` | string | 必填 |

### `schedule.get`

请求 `ScheduleGetRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 可选 |

响应 `ScheduleTaskDto`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `name` | string | 必填 |
| `method` | string | 必填 |
| `methodLabel` | string | 必填 |
| `params` | JsonObject | 必填 |
| `frequency` | string | 必填 |
| `time` | string | 必填 |
| `intervalMinutes` | integer | 必填 |
| `runAt` | string | 必填 |
| `enabled` | boolean | 必填 |
| `scheduleText` | string | 必填 |
| `nextRun` | string | 必填 |
| `lastRun` | string | 必填 |
| `lastStatus` | string | 必填 |
| `lastError` | string | 必填 |
| `lastResult` | string | 必填 |
| `createdAt` | string | 必填 |
| `updatedAt` | string | 必填 |
| `risk` | string | 可选 |
| `owner` | string | 可选 |

### `schedule.list`

请求 `ScheduleListRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `includeDisabled` | boolean | 可选 |

响应 `ScheduleListResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `tasks` | ScheduleTaskDto[] | 必填 |
| `count` | integer | 必填 |
| `methods` | ScheduleMethodDto[] | 必填 |
| `serverTime` | string | 必填 |

### `schedule.methods`

请求：无参数

响应 `ScheduleMethodListResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `methods` | ScheduleMethodDto[] | 必填 |
| `count` | integer | 必填 |

### `schedule.run`

请求 `ScheduleRunRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 可选 |

响应 `ScheduleTaskDto`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `name` | string | 必填 |
| `method` | string | 必填 |
| `methodLabel` | string | 必填 |
| `params` | JsonObject | 必填 |
| `frequency` | string | 必填 |
| `time` | string | 必填 |
| `intervalMinutes` | integer | 必填 |
| `runAt` | string | 必填 |
| `enabled` | boolean | 必填 |
| `scheduleText` | string | 必填 |
| `nextRun` | string | 必填 |
| `lastRun` | string | 必填 |
| `lastStatus` | string | 必填 |
| `lastError` | string | 必填 |
| `lastResult` | string | 必填 |
| `createdAt` | string | 必填 |
| `updatedAt` | string | 必填 |
| `risk` | string | 可选 |
| `owner` | string | 可选 |

### `schedule.update`

请求 `ScheduleUpdateRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 可选 |
| `name` | string | 可选 |
| `method` | string | 可选 |
| `params` | JsonObject | 可选 |
| `frequency` | string | 可选 |
| `time` | string | 可选 |
| `intervalMinutes` | integer | 可选 |
| `runAt` | string | 可选 |
| `enabled` | boolean | 可选 |

响应 `ScheduleTaskDto`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `id` | string | 必填 |
| `name` | string | 必填 |
| `method` | string | 必填 |
| `methodLabel` | string | 必填 |
| `params` | JsonObject | 必填 |
| `frequency` | string | 必填 |
| `time` | string | 必填 |
| `intervalMinutes` | integer | 必填 |
| `runAt` | string | 必填 |
| `enabled` | boolean | 必填 |
| `scheduleText` | string | 必填 |
| `nextRun` | string | 必填 |
| `lastRun` | string | 必填 |
| `lastStatus` | string | 必填 |
| `lastError` | string | 必填 |
| `lastResult` | string | 必填 |
| `createdAt` | string | 必填 |
| `updatedAt` | string | 必填 |
| `risk` | string | 可选 |
| `owner` | string | 可选 |

### `shop.get`

请求：无参数

响应 `ShopViewResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `username` | string | 必填 |
| `password_set` | boolean | 必填 |
| `keywords` | string[] | 必填 |
| `output_dir` | string | 必填 |
| `batch_size` | integer | 必填 |
| `batch_gap` | integer | 必填 |
| `click_image` | boolean | 必填 |
| `headless` | boolean | 必填 |
| `debug_dir` | string | 必填 |

### `shop.manualLogin`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `shop.openDebug`

请求：无参数

响应 `PathOpenedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `ok` | boolean | 必填 |
| `path` | string | 必填 |

### `shop.openOutput`

请求：无参数

响应 `PathOpenedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `ok` | boolean | 必填 |
| `path` | string | 必填 |

### `shop.probe`

请求 `ShopProbeRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `keyword` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `shop.run`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `shop.save`

请求 `ShopSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `username` | string | 可选 |
| `password` | string | 可选 |
| `keywords` | string[] | 可选 |
| `outputDir` | string | 可选 |
| `batchSize` | JsonNode | 可选 |
| `batchGap` | JsonNode | 可选 |
| `clickImage` | JsonNode | 可选 |
| `headless` | JsonNode | 可选 |

响应 `ShopViewResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `username` | string | 必填 |
| `password_set` | boolean | 必填 |
| `keywords` | string[] | 必填 |
| `output_dir` | string | 必填 |
| `batch_size` | integer | 必填 |
| `batch_gap` | integer | 必填 |
| `click_image` | boolean | 必填 |
| `headless` | boolean | 必填 |
| `debug_dir` | string | 必填 |

### `shop.stop`

请求：无参数

响应 `OkResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `ok` | boolean | 必填 |

### `storage.clearCache`

请求：无参数

响应：`JsonObject`

### `storage.info`

请求：无参数

响应 `StorageInfoResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `data_dir` | string | 可选 |
| `cache_dir` | string | 可选 |
| `config_path` | string | 可选 |
| `log_path` | string | 可选 |
| `cache_bytes` | number | 可选 |
| `data_bytes` | number | 可选 |

### `storage.move`

请求 `StorageMoveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `dataDir` | string | 可选 |
| `cacheDir` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `sys.openPath`

请求 `SysPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |

响应：`JsonObject`

### `sys.paths`

请求：无参数

响应：`JsonObject`

### `sys.ping`

请求：无参数

响应：`JsonObject`

### `sys.plugins`

请求：无参数

响应 `PluginListResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `dir` | string | 必填 |
| `count` | integer | 必填 |
| `failed` | integer | 必填 |
| `plugins` | PluginInfoDto[] | 必填 |

### `sys.reveal`

请求 `SysPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |

响应：`JsonObject`

### `sys.schema`

请求 `SchemaQuery`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `module` | string | 可选 |
| `verbose` | boolean | 可选 |

响应 `SchemaResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `protocol` | integer | 必填 |
| `total` | integer | 必填 |
| `typed` | integer | 必填 |
| `methods` | MethodSchema[] | 必填 |
| `concreteResponses` | integer | 可选 |
| `genericResponses` | integer | 可选 |

### `sys.shutdown`

请求：无参数

响应：`JsonObject`

### `sys.version`

请求：无参数

响应：`JsonObject`

### `task.cancel`

请求 `TaskCancelRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 可选 |

响应 `TaskOk`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `ok` | boolean | 必填 |

### `task.clear`

请求：无参数

响应 `TaskClearResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `cleared` | integer | 必填 |

### `task.detail`

请求 `TaskJobRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 可选 |

响应 `JobHistoryEntry`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |
| `status` | string | 必填 |
| `created` | datetime | 必填 |
| `finished` | datetime | 可选 |
| `result` | JsonNode | 可选 |
| `error` | string | 可选 |

### `task.history`

请求：无参数

响应 `TaskHistoryResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `jobs` | JobHistoryEntry[] | 必填 |

### `task.list`

请求：无参数

响应 `TaskListResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `jobs` | TaskListItem[] | 必填 |

### `task.snapshot`

请求 `TaskJobRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 可选 |

响应 `JobSnapshot`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |
| `status` | string | 必填 |
| `phase` | string | 必填 |
| `done` | number | 必填 |
| `total` | number | 必填 |
| `text` | string | 必填 |
| `result` | JsonNode | 可选 |
| `error` | string | 可选 |

### `toolbox.banfangExport`

请求 `ToolboxPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应：`JsonObject`

### `toolbox.banfangScan`

请求 `ToolboxScanRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `pageSize` | integer | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `toolbox.banfangStop`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `toolbox.close`

请求：无参数

响应：`JsonObject`

### `toolbox.exportRedeem`

请求 `ToolboxPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应：`JsonObject`

### `toolbox.get`

请求：无参数

响应：`JsonObject`

### `toolbox.importTable`

请求 `ToolboxPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应：`JsonObject`

### `toolbox.open`

请求 `ToolboxOpenRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `url` | string | 可选 |
| `lastDir` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `toolbox.save`

请求 `ToolboxSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `url` | string | 可选 |
| `delay` | integer | 可选 |
| `pageSize` | integer | 可选 |
| `lastDir` | string | 可选 |

响应：`JsonObject`

### `toolbox.start`

请求 `ToolboxStartRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `codeCol` | integer | 可选 |
| `statusCol` | integer | 可选 |
| `delay` | integer | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `toolbox.status`

请求：无参数

响应：`JsonObject`

### `toolbox.test`

请求 `ToolboxTestRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `kind` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `toolbox.xianyuExport`

请求 `ToolboxPathRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |

响应：`JsonObject`

### `toolbox.xianyuScan`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `update.check`

请求 `UpdateCheckRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `force` | boolean | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `update.clearCache`

请求：无参数

响应：`JsonObject`

### `update.download`

请求：无参数

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `update.envCheck`

请求 `UpdateCheckRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `force` | boolean | 可选 |

响应：`JsonObject`

### `update.envDownload`

请求 `EnvDownloadRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `version` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `update.envInfo`

请求：无参数

响应 `UpdateEnvInfoResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `local` | string | 可选 |
| `required` | string | 可选 |
| `repo` | string | 可选 |
| `release_url` | string | 可选 |
| `has_token` | boolean | 可选 |
| `cache` | UpdateEnvInfoCacheDto | 必填 |
| `staged` | string | 可选 |

### `update.envInstall`

请求 `EnvInstallRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `stage` | string | 可选 |

响应：`JsonObject`

### `update.info`

请求：无参数

响应 `UpdateInfoResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `version` | string | 可选 |
| `build` | string | 可选 |
| `describe` | string | 可选 |
| `frozen` | boolean | 可选 |
| `install_dir` | string | 可选 |
| `release_url` | string | 可选 |
| `repo` | string | 可选 |
| `token_set` | boolean | 可选 |
| `auto_check` | boolean | 可选 |
| `skipped_version` | string | 可选 |
| `cache_bytes` | number | 可选 |
| `staged` | UpdateStagedInfoDto | 可选 |
| `log_path` | string | 可选 |
| `data_dir` | string | 可选 |
| `config_path` | string | 可选 |

### `update.install`

请求 `UpdateInstallRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `stage` | string | 可选 |

响应：`JsonObject`

### `update.openRelease`

请求：无参数

响应：`JsonObject`

### `update.openTokenPage`

请求：无参数

响应：`JsonObject`

### `update.save`

请求 `UpdateSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `repo` | string | 可选 |
| `token` | string | 可选 |
| `clearToken` | boolean | 可选 |
| `autoCheck` | boolean | 可选 |

响应 `UpdateInfoResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `version` | string | 可选 |
| `build` | string | 可选 |
| `describe` | string | 可选 |
| `frozen` | boolean | 可选 |
| `install_dir` | string | 可选 |
| `release_url` | string | 可选 |
| `repo` | string | 可选 |
| `token_set` | boolean | 可选 |
| `auto_check` | boolean | 可选 |
| `skipped_version` | string | 可选 |
| `cache_bytes` | number | 可选 |
| `staged` | UpdateStagedInfoDto | 可选 |
| `log_path` | string | 可选 |
| `data_dir` | string | 可选 |
| `config_path` | string | 可选 |

### `update.skip`

请求 `UpdateSkipRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `version` | string | 可选 |

响应：`JsonObject`

### `update.state`

请求：无参数

响应 `UpdateStateResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `download` | JobSnapshot | 可选 |
| `environment` | JobSnapshot | 可选 |

### `xiumi.export`

请求 `XiumiTransferRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |
| `includeSecrets` | boolean | 可选 |

响应 `XiumiExportResult`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 必填 |
| `includesSecrets` | boolean | 必填 |
| `accounts` | integer | 必填 |
| `portalAccounts` | integer | 必填 |
| `bytes` | integer | 必填 |

### `xiumi.get`

请求：无参数

响应 `XiumiSettings`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `portal` | string | 必填 |
| `account` | string | 必填 |
| `category` | string | 必填 |
| `portalUsername` | string | 可选 |
| `portalPasswordSet` | boolean | 可选 |
| `portalLang` | string | 可选 |
| `headless` | boolean | 可选 |
| `accounts` | XiumiAccountView[] | 可选 |
| `portalAccounts` | PortalAccountView[] | 可选 |
| `message` | string | 可选 |
| `ok` | boolean | 可选 |

### `xiumi.import`

请求 `XiumiTransferRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |
| `includeSecrets` | boolean | 可选 |

响应 `XiumiSettings`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `portal` | string | 必填 |
| `account` | string | 必填 |
| `category` | string | 必填 |
| `portalUsername` | string | 可选 |
| `portalPasswordSet` | boolean | 可选 |
| `portalLang` | string | 可选 |
| `headless` | boolean | 可选 |
| `accounts` | XiumiAccountView[] | 可选 |
| `portalAccounts` | PortalAccountView[] | 可选 |
| `message` | string | 可选 |
| `ok` | boolean | 可选 |

### `xiumi.previewImport`

请求 `XiumiTransferRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `path` | string | 可选 |
| `includeSecrets` | boolean | 可选 |

响应 `XiumiImportPreview`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `file` | string | 必填 |
| `exportedAt` | string | 必填 |
| `includesSecrets` | boolean | 必填 |
| `accounts` | integer | 必填 |
| `portalAccounts` | integer | 必填 |
| `missingPasswords` | integer | 必填 |
| `warnings` | string[] | 可选 |

### `xiumi.run`

请求 `XiumiRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `action` | string | 必填 |
| `query` | string | 可选 |
| `articleUrl` | string | 可选 |
| `account` | string | 可选 |
| `portal` | string | 可选 |
| `title` | string | 可选 |
| `category` | string | 可选 |
| `block` | string | 可选 |
| `loginAccount` | string | 可选 |
| `portalLoginAccount` | string | 可选 |
| `portalLoginLabel` | string | 可选 |

响应 `JobStartedResponse`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `job` | string | 必填 |
| `name` | string | 必填 |

### `xiumi.save`

请求 `XiumiSaveRequest`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `portal` | string | 可选 |
| `account` | string | 可选 |
| `category` | string | 可选 |
| `portalUsername` | string | 可选 |
| `portalPassword` | string | 可选 |
| `portalLang` | string | 可选 |
| `headless` | boolean | 可选 |
| `accounts` | XiumiAccountInput[] | 可选 |
| `portalAccounts` | PortalAccountInput[] | 可选 |

响应 `XiumiSettings`：

| 字段 | 类型 | 必填 |
| --- | --- | --- |
| `portal` | string | 必填 |
| `account` | string | 必填 |
| `category` | string | 必填 |
| `portalUsername` | string | 可选 |
| `portalPasswordSet` | boolean | 可选 |
| `portalLang` | string | 可选 |
| `headless` | boolean | 可选 |
| `accounts` | XiumiAccountView[] | 可选 |
| `portalAccounts` | PortalAccountView[] | 可选 |
| `message` | string | 可选 |
| `ok` | boolean | 可选 |

---

## 新增一个契约方法

```csharp
// 1) 定义 DTO（放 Contracts/，前后端共享）
public sealed record EchoQuery(string Text, int Times = 1);
public sealed record EchoResult(string Echo, int Length);

// 2) 在任意域的 Register() 里登记
RpcContracts.Map.Handle<EchoQuery, EchoResult>("demo.echo",
    q => new EchoResult(string.Concat(Enumerable.Repeat(q.Text, q.Times)), q.Text.Length));
```

3) `dotnet build src/DxCore` → `python tools/gen_api_doc.py`，文档自动出现这个方法。

业务错误用 `throw new RpcException("not_found", "...")`，前端拿到的 `error.code` 就是它。
