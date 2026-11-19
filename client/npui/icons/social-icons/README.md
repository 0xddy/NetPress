# WordPress 社交服务图标与基础样式

来源为参考版本 WordPress 7.1.4 的 `wp-includes/blocks/social-link.php`、Gutenberg 打包脚本 `social-link/variations.mjs` 及 `social-links/style.css`。版权归 WordPress 贡献者，许可 GPL-2.0-or-later，沿用仓库其他 WordPress 图标的归属与分发要求。

JSON 是前后台共用的49项品牌路径资料：48个可插入服务以及仅供前台未知服务回退的 Share。生成的 TypeScript 交给编辑器 SDK，服务端将同一 JSON 嵌入程序集后经 `IconSvg` 安全投影。运行时不读站点文件或远端图标。原生 Tumblr SVG 的多余 `</path>` 在生成时整理，路径不变，与浏览器忽略多余闭合标签的结果一致。

在仓库根运行（只读取缓存，不执行 PHP）：

```powershell
python -I client/npui/icons/social-icons/extract.py artifacts/editor-next-query-source/wp-final-entries/social-link.php artifacts/wp-source/wp-includes/js/dist/block-library.js artifacts/editor-next-query-source/wp-final-entries/social-links/style.css
```
