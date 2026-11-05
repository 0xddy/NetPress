# @wordpress/icons（第三方，GPLv2 或更高版本）

`wp-icons.json` 里的图标取自 WordPress 自带的 @wordpress/icons 图标库（参考站 `wp-includes/js/dist/*.js` 里打包的
`packages/icons/build-module/library/*`），用在照 WordPress 重做的区块编辑器上（头部按钮、插入器、列表视图、
区块工具栏、侧栏），让编辑器与 WordPress 一模一样（用户 2026-10-26 的要求，见 docs/plan/43-block-editor-wp.html）。

- 来源：<https://github.com/WordPress/gutenberg/tree/trunk/packages/icons>，随 WordPress 7.1 分发
- 版权：WordPress 贡献者
- 许可：GNU General Public License v2.0 或更高版本（GPL-2.0-or-later），全文见 <https://www.gnu.org/licenses/old-licenses/gpl-2.0.html>

**注意**：NetPress 本身是 Apache-2.0。这些图标保持 GPL，分发带有它们的 NetPress 时要满足 GPL 对这部分的要求。
它们出现在这个目录与由它生成的表里（`client/editor-sdk/src/ui/icons.g.ts` 的 `WP_ICONS`）。
`client/editor/src/canvas/views/QueryStarter.tsx` 的四个 48px 样式变化图标取自同一参考站的
`core/query`，对应 Gutenberg `packages/block-library/src/query/variations.js`，沿用上述版权与许可。
`icon` 的插入器标记来自 Gutenberg `packages/block-library/src/icon/icon.js` 的 24px 图形，提取器同时处理这个来源；它不属于内容图标选择器的独立 88 项图标库。

重新提取：`tools/wp-compare/fetch-wp-source.sh` 拷出参考站的脚本后，在本目录
`python -I extract.py ../../../../artifacts/wp-source/wp-includes/js/dist`（要的图标名在 `extract.py` 的 `KEEP` 里），
再在 `client/editor` 下跑 `node scripts/icons.mjs`。
