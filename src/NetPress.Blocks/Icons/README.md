# WordPress 核心图标库

`core-icons.json` 保存 WordPress 参考版本 7.1.4 的 88 个内容图标，与编辑器工具栏使用的 `@wordpress/icons` 图标集独立。

- 原始清单：`wp-includes/assets/icon-library-manifest.php`。
- SVG 来源：`wp-includes/images/icon-library/*.svg`，版权归 WordPress 贡献者。
- 许可：GPL-2.0-or-later；沿用仓库现有 WordPress 图标资源的许可与归属说明。
- 标签按原生清单保留，中文译文取参考站的 `zh_CN.mo` 中 `icon label` 上下文。

JSON 的名称与源码来自清单；标签字段为 `IconLibrary.*` 本地化键。登记时经过 SDK `IconSvg` 白名单，不信任 JSON 或插件传入的 SVG。运行期只读已冻结的目录，不通过图标名读取文件。

重新生成：在仓库根目录运行 `python -I src/NetPress.Blocks/Icons/extract.py <icon-library-manifest.php> <SVG目录>`，随后同步清单新增标签的本地化资源。脚本只读原生文件，不执行 PHP，不连接参考站。
