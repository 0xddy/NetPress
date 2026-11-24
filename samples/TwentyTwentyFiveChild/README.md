# Twenty Twenty-Five 子主题示例

此示例的主题 ID 是 `twentytwentyfive-child`，父主题为 `twentytwentyfive`。它提供 `theme.json`（含少量 `styles.css` 增量规则）、`parts/footer.liquid` 和 `locales/en.json`：模板、样板、令牌与资源继续继承父主题，页脚片段输出 `footer` 区域、隐私政策链接并追加本站名称与「NetPress 子主题示例」。

父主题须先存在；主题安装不会把父主题一起打进子主题包。父主题的使用范围与许可见 [主题说明](../../themes/twentytwentyfive/README.md) 和 [UPSTREAM.txt](../../themes/twentytwentyfive/UPSTREAM.txt)。

## 打包与安装

从仓库根目录执行，输出目录须已存在；下面直接将 ZIP 写到当前目录：

```sh
dotnet run --project src/NetPress.Cli -- theme pack ./samples/TwentyTwentyFiveChild -o ./twentytwentyfive-child.zip
dotnet run --project src/NetPress.Cli -- theme install ./twentytwentyfive-child.zip --activate
```

命令行与宿主须使用同一数据库配置和数据目录；自定义数据目录时，在 `theme` 前加 `--data-directory <站点目录>`。安装后也可单独切换：

```sh
dotnet run --project src/NetPress.Cli -- theme use twentytwentyfive-child
```

后台安装入口是「外观 → 主题 → 添加主题 → 上传主题」，选择 ZIP 后安装并启用。如果将 ZIP 放在自己管理的 HTTPS 下载地址，可用 `netpress theme install <HTTPS包地址> --activate`，或在后台填写该地址。

## 查看与编辑

打开默认布局的首页或单篇页面，页脚会在父主题的原始区域内容之后显示附加文字。在 `/admin/themes/twentytwentyfive-child/regions/footer` 编辑子主题自己的页脚区域；保存写入本站数据库，不修改父主题原件。恢复默认后会重新使用父主题提供的区域默认区块。

本示例的页脚固定引用 `footer` 区域，不切换 `footer-columns` 或 `footer-newsletter`。它演示 Liquid 文件覆盖。父主题的完整博客设计使用独立展开的页眉页脚树，不经过 `parts/footer.liquid`，因此那些页面不会出现本示例的附加文字，也不会随共享区域一起变化。可在子主题设置中将 `blogLayout`、`articleLayout` 设为 `default` 查看默认框架的覆盖效果。

原设计中的英语文字与演示链接可以编辑。图案素材仍引用父主题的稳定 `current` 地址，不会自动复制到子主题或媒体库；父主题卸载或移除后不保证这些素材可用。父主题的原 PHP 不执行。

父主题升级不会直接覆盖本示例文件，但子主题仍会继承更新后的未覆盖文件与资源。升级前备份数据库和站点数据；已有 Aurora 子主题应按新布局手工调整，不应仅改 `parent` 后假定原定制仍适用。
