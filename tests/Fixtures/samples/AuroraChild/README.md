# Aurora 子主题示例

`aurora-child`（版本 `0.1.0`）依赖父主题 `aurora`。安装和启用前，宿主的主题目录中必须已有 Aurora（仓库的 `themes/aurora`）；子主题包不包含父主题。

## 目录与继承

```text
AuroraChild/
├── theme.json           # 声明主题 ID、版本和 parent: aurora
├── parts/
│   └── footer.liquid    # 唯一覆盖的模板文件
└── README.md
```

子主题只在父主题页脚的 `site-footer` class 后追加 `aurora-child-footer`，保留 `footer-widgets` 区域、`footer` 菜单、站点名称和隐私政策链接。首页、文章模板、`layouts/base.liquid`、页眉和资源均继承 Aurora；父布局渲染 `parts/footer` 时优先使用子主题片段。无需复制或修改父主题文件，也无需新增翻译。

## 打包

从仓库根目录运行：

```powershell
dotnet run --project src/NetPress.Cli -- theme pack samples/AuroraChild -o artifacts/packages/aurora-child.zip
```

生成的 ZIP 可以通过后台「上传主题」安装；安装后在主题列表启用 Aurora Child。

## 命令行安装与启用

以下命令在已配置目标站点的仓库根目录执行。本地 ZIP 安装后可单独启用：

```powershell
dotnet run --project src/NetPress.Cli -- theme install artifacts/packages/aurora-child.zip
dotnet run --project src/NetPress.Cli -- theme use aurora-child
```

也可把 ZIP 放到可下载的 HTTP/HTTPS 地址，通过 URL 安装并立即启用（将示例地址替换为实际发布地址）：

```powershell
dotnet run --project src/NetPress.Cli -- theme install https://example.com/themes/aurora-child.zip --activate
```

`theme install` 接受本地包路径或 HTTP/HTTPS 包地址；`--activate` 表示安装成功后启用。以上参数已按 `theme pack --help`、`theme install --help` 和 `theme use --help` 核实。

## 渲染验证

`tests/NetPress.Content.Tests/ThemeSystemTests.cs` 的实际示例场景把仓库中的 Aurora 和本示例复制到临时主题目录，在同一站点请求首页与文章，验证父布局、父模板和子页脚共同生效，并核对父主题文件未变化。
