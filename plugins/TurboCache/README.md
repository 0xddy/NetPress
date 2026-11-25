# TurboCache

NetPress 原生入口级极速缓存与 Core Web Vitals 优化插件，面向自托管与个人站长做到「启用即满血、压榨 Kestrel + .NET 10 极限性能」。

## 核心能力

1. **Pre-Shell 入口级零拷贝缓存（`IFastPageCache`）**：无登录态公开请求直接在 `ShellMiddleware` 创建 DI 作用域之前由内存 L0 槽位直出，0 DB 查询、0 模板渲染、0 动态压缩开销。
2. **写时预压缩多表示（Brotli + Gzip + ETag 304）**：缓存写入时一次性生成预压缩字节块，命中直接零拷贝 `BodyWriter.WriteAsync`，并内置 weak ETag 与 `If-None-Match` 304 瞬回。
3. **进程内写入追踪 + Single-Flight + 真 SWR**：经由宿主数据库写追踪，无写入时 0 查库直接命中；冷缓存并发请求自动 Single-Flight 合并；文案编辑后 0ms 返回旧版并异步后台静默刷新。
4. **Core Web Vitals 全自动加速**：Auto-LCP 首屏主图 `fetchpriority="high"` 与 `<link rel="preload">`、HTTP `Link` Early Hints、图片懒加载、AVIF/WebP 自动协商、Speculation Rules 站内瞬开。
5. **三档一键预设与可视化驾驶舱**：`安全兼容` / `极速均衡` / `极限压榨`，附带实时命中率与 P50/P95/P99 微秒延迟、URL 透视器与进程内一键全站预热。
