# Memcached 缓存

Memcached Cache 是 NetPress 的可选官方插件，为站点提供共享对象缓存与输出缓存存储。

## 配置连接

1. 在「设置 → 缓存连接」打开 Memcached 标签。如果标签提示 Memcached Cache 尚未启用，到「插件」页启用它，再回到此处。插件启用后，也可从插件列表或详情页的「设置」直接进入该标签。
2. 填写 Memcached 主机名或 IP 地址及端口。端口默认是 `11211`。
3. 点击「测试连接」检查当前表单中的地址。测试使用短期键验证写入、读取和删除。表单仍保留待保存的更改。
4. 勾选「启用 Memcached 缓存」并保存。站点节点会应用新连接。使用 Total Cache 时，可在性能设置里选择 Memcached 存放页面及公开读取缓存。

取消勾选「启用 Memcached 缓存」并保存可暂停连接。仍可在 Memcached 标签中编辑和测试连接。缓存调用会按各功能的规则回源。

## 部署默认值与多节点

- 启用插件后，原有 `ConnectionStrings__memcached`（例如 `cache.internal:11211`）用作部署默认连接。后台保存的设置优先，包括显式关闭连接。所有节点应使用相同的部署默认连接和站点数据库。
- 只有一个公布的共享对象缓存提供方时，宿主自动选择它。Memcached 与 Redis 等提供方同时启用时，在各节点设置 `ObjectCache__Provider=core.memcached` 可指定 Memcached。输出缓存使用存储键 `memcached`。
