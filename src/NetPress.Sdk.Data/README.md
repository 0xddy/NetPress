# NetPress.Sdk.Data

NetPress 插件数据层 SDK。只有需要自建表的插件才引用：`PluginDbContext` 基类与中立列类型辅助方法（`Json()`、`Text()`、`Timestamp()`），一套 EF 迁移在 PostgreSQL 和 SQLite 上都能跑。

大多数插件停在设置（`ISiteSettings<T>`）、内容类型字段或插件文档存储这三级，不需要这个包。
