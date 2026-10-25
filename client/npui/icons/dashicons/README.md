# Dashicons（第三方，GPLv2 或更高版本）

`dashicons.json` 里的图标路径取自 WordPress 自带的 Dashicons 图标集（`wp-includes/fonts/dashicons.svg`），
用在后台左侧菜单、管理栏、编辑框按钮与经典编辑器工具条上，让后台与 WordPress 一模一样（用户 2026-10-25 的要求）。

- 来源：<https://github.com/WordPress/dashicons>，随 WordPress 7.1 分发
- 版权：WordPress 贡献者
- 许可：GNU General Public License v2.0 或更高版本（GPL-2.0-or-later），全文见 <https://www.gnu.org/licenses/old-licenses/gpl-2.0.html>

**注意**：NetPress 本身是 Apache-2.0。这些图标保持 GPL，分发带有它们的 NetPress 时要满足 GPL 对这部分的要求。
它们只出现在这个目录与由它生成的两张表里（`src/NetPress.UI/Icons/NpIconPaths.g.cs` 的 `DashiconPaths`、
`client/editor-sdk/src/ui/icons.g.ts` 的 `DASHICON_PATHS`）；要换回 NP/UI 自画的实心图标（`../filled.py`），删掉
`dashicons.json` 再重新生成即可，组件代码不用改。

重新提取：`tools/wp-compare/fetch-wp-source.sh` 拷出参考站的字体后，
`python -I extract.py ../../../../artifacts/wp-source/wp-includes/fonts/dashicons.svg`，再跑 npui 与 editor 的 `scripts/icons.mjs`。
