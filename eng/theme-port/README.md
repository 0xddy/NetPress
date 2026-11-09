# Twenty Twenty-Five 离线移植

在仓库根目录运行本目录的工具，将 **Twenty Twenty-Five 1.5** 的设计资源转换为 NetPress 主题。工具不安装或执行 WordPress/PHP，不创建 WordPress 整站编辑实体。现有 Liquid 布局、区域接线、翻译文件和授权文件由仓库维护，生成器不会替代这些文件。

## 固定输入

- ZIP：<https://downloads.wordpress.org/theme/twentytwentyfive.1.5.zip>
- SHA-256：`f333ce53aaa4049639298247d03480a4bd9b56fa8f0fea0440da262d7d595ba4`
- 本地临时 ZIP：`artifacts/twentytwentyfive/upstream/theme.zip`
- 解压根目录：`artifacts/twentytwentyfive/upstream/twentytwentyfive`
- 持久逐文件校验清单：[upstream-manifest.json](../../themes/twentytwentyfive/upstream-manifest.json)，共 235 个文件。
- 生成目标：`themes/twentytwentyfive`。

本轮已核对本地 ZIP 的上述哈希。下载曾优先使用 `http://127.0.0.1:10886`，本机代理拒绝连接后改用直连；没有修改 Git 或全局代理设置。以下是等效的 PowerShell 下载参考写法，此封装未再次联网执行；代理失败时应显式检查错误再决定是否直连，不应默认绕过代理。

```powershell
$archiveUri = 'https://downloads.wordpress.org/theme/twentytwentyfive.1.5.zip'
$archivePath = 'artifacts/twentytwentyfive/upstream/theme.zip'
New-Item -ItemType Directory -Path 'artifacts/twentytwentyfive/upstream' -Force | Out-Null
Invoke-WebRequest -Uri $archiveUri -Proxy 'http://127.0.0.1:10886' -OutFile $archivePath
if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant() -ne 'f333ce53aaa4049639298247d03480a4bd9b56fa8f0fea0440da262d7d595ba4') {
    throw '上游 ZIP 校验失败'
}
```

解压必须限制在临时 `artifacts` 目录。本轮使用 Python `zipfile`，先对每个成员的最终路径进行目录边界校验，再 `extractall`。以下片段保留同一校验步骤，不删除现有文件：

```powershell
@'
from pathlib import Path
from zipfile import ZipFile
import hashlib

destination = Path("artifacts/twentytwentyfive/upstream").resolve()
archive = destination / "theme.zip"
expected = "f333ce53aaa4049639298247d03480a4bd9b56fa8f0fea0440da262d7d595ba4"
if hashlib.sha256(archive.read_bytes()).hexdigest() != expected:
    raise ValueError("上游 ZIP 校验失败")
with ZipFile(archive) as bundle:
    for member in bundle.infolist():
        (destination / member.filename).resolve().relative_to(destination)
    bundle.extractall(destination)
'@ | python -
```

## 已执行的生成命令

使用仓库的 .NET 10 工具链和 Python 3。本轮文档整理环境为 Python 3.12.9。两个生成器都只接受两个位置参数：源主题目录、输出主题目录；两者必须使用独立目录。以下命令均从仓库根目录运行，参数已用于本轮生成：

```powershell
dotnet run --project eng/theme-port/ThemePort.csproj -c Release -- artifacts/twentytwentyfive/upstream/twentytwentyfive themes/twentytwentyfive
python eng/theme-port/style-port.py artifacts/twentytwentyfive/upstream/twentytwentyfive themes/twentytwentyfive
```

C# 工具复用 `HtmlBlockConverter`，生成 98 个图案、7 个部件正文、8 个模板正文，共 113 个 `patterns/**/*.json`，并写入临时 `artifacts/twentytwentyfive/conversion.json`。它按官方 `Slug` 命名；其中 `banner-with-description-and-images-grid.php` 对应 `banner-description-images-grid.json`，`template-single-left-aligned-content.php` 对应 `post-with-left-aligned-content.json`。区块 ID 由输出路径、树内路径和类型确定，不包含时间或机器路径。

Python 工具生成 `theme.json`、23 个可切换风格（8 个整体、8 个配色、7 个字体）、5 个区段样式、4 个 JSON 区块样式及 functions.php 中的对勾列表样式、`assets/main.css`、`assets/editor.css` 和 `styles/source-map.txt`。区段/区块样式编译进主题与各风格的 `styles.css` 字段，并登记到 `blockStyles`；不会为此生成独立的 `styles.css` 文件。

上游纵向页眉使用 sticky，生成器将 `appearanceTools` 下这项能力显式映射为原生 `settings.position.sticky=true`，沿用 NetPress 已有的组定位控件与渲染。

上游大字号站点标题的 100px 参与 WordPress 流体排版。转换器为八处模板与图案生成同一个主题类，沿用 320–1340px 视口的流体区间。区域编辑器随画布宽度计算字号，作者可以通过字号控件覆盖主题值。

生成器不复制二进制资源。主题中的 `assets/fonts/**`、`assets/images/**` 与上游同路径文件逐个校验相同；`screenshot.png` 保存为 `assets/screenshot.png`，上游 `readme.txt` 保存为 `UPSTREAM.txt`。重新从空目录组装时，还须复制这些文件，以及仓库维护的 Liquid、`locales`、`COPYING` 和校验清单。`port-report.json` 的 `resourceMappings` 给出全部 235 个上游文件的去向，未进入运行时的文件也有明确说明。

资源 URL 固定为 `/_themes/twentytwentyfive/current/`，路由根就是输出主题的 `assets` 目录。上游 `assets/images/example.webp` 对应 `/_themes/twentytwentyfive/current/images/example.webp`；字体同理使用 `current/fonts/...`，不能重复添加 `assets` 路径段。

## 失败策略与差异

静态 PHP 解释器只接受已盘点的翻译、转义、`printf`、字符串连接和主题目录 URI 调用；未知函数、参数形式、翻译域和未闭合表达式会失败。它保留英文 msgid，不执行 PHP，不伪装为已完成 WordPress 中文翻译。图案/部件引用必须存在且无循环；源文件数量、slug、边界、已知适配表达式或资源存在性不符也会失败。C# 在全部资源转换校验成功后才开始写出；这不等同于文件系统写入事务。

Python 对未知设计属性、未核对的区块、未处理的样式字段、无法解析的流式字号/双色滤镜、缺失字体及样式数量变化报错。它会按顺序写文件，失败时需修正原因后整批重跑并检查差异。

区块属性投影与上述严格输入校验分开处理：`attributeProjection` 保留全部未匹配项供审核，既有已确认限制，也有原生别名、默认值和规范化差异。不能把“成功生成”或“没有 HTML 降级块”称为视觉与语义完全无损。当前确认项如下：

| 项目 | 当前处理与限制 |
| --- | --- |
| `binding-format` | 使用当前文章的形式名称，标准形式为空。导出 WordPress 区块时还原 `twentytwentyfive/format` 声明。 |
| 图案/模板部件 | 引用递归展开为原生区块副本；不提供 WordPress 共享整站编辑实体。8 个模板正文最外层 header/footer 移交 Liquid 区域。 |
| `group` 导航语义 | `post-navigation` 及其引用副本保留 `tagName=nav` 和可访问名称 `Post navigation`。 |
| `quote` 折叠 | `testimonials-2-col` 的两个单段落引语转为 `quote.text`，正文仍在；16 个源节点变为 14 个结果节点，两个段落的 `lineHeight=1.1` 未保留。 |
| 空视频 | `grid-videos` 的 6 个空 `figure` 转为无源原生视频区块，连同引用副本共 12 个。访客端保留空框所占的网格间距。编辑器里可上传视频，空框加入视频后沿用原版关闭播放控件的默认值，可由作者开启。 |
| 已知文字样式 | 7 处 `clamp(1rem, 380px, 24vw)` 字号与 7 处链接颜色经 `customCss` 适配；原生字号控件仍不支持 clamp。适配按源层级路径匹配最终节点，记录区块 ID、原路径和 CSS。 |
| 商品和简历标题 | 上游 9.6rem、22rem 标题通过主题类应用原版流体字号，随访客视口或编辑画布缩放。注释标题沿用样式默认字号。 |
| 联系地点图 | 上游地点图的注释声明方形裁切，保存的图片标记没有相应样式。原版访客和区块编辑器均使用图片原始比例。仅该样板按实际标记移植，作者可继续在图片区块中设置比例。 |
| 社交页脚间距 | 原版主题登记了 20 至 80 的间距，社交页脚却引用 10。该处按原版访客的零间距转换，作者可在分组中重新设置。 |
| 分类、文案与品牌 | 保留原版样板分类和预览排版宽度，`wp_template` 适配为本站的 `template`。正文和图案标题保留英文 msgid。运行时页脚品牌链接改为 NetPress，原作者与资源授权保留在 `UPSTREAM.txt`。 |

本轮转换输出 2,876 个原生区块，`core/html=0`、`core/freeform=0`。113 个区块树和临时转换报告已连续重生成并核对 SHA-256 一致。Release 构建零警告，定点格式检查通过；这些是工具校验，不替代站点渲染、交互和资源请求验收。

## 更新持久报告

临时转换报告完整保存在主题的 [port-report.json](../../themes/twentytwentyfive/port-report.json)，额外合并固定 ZIP 身份、235 项资源映射和统计。所有源路径相对上游目录，所有输出路径相对主题目录；不写入时间、用户目录或盘符。

生成器重跑后，从仓库根目录执行以下片段更新持久报告。该片段已用于本轮报告生成；它保留临时报告的全部逐图案引用、属性差异和 CSS 适配条目，并检查复制资源的哈希。

```powershell
@'
import hashlib
import json
import re
from collections import Counter
from pathlib import Path

theme = Path("themes/twentytwentyfive")
report = json.loads(Path("artifacts/twentytwentyfive/conversion.json").read_text(encoding="utf-8-sig"))
manifest = json.loads((theme / "upstream-manifest.json").read_text(encoding="utf-8-sig"))
patterns = {item["source"]: item["output"] for item in report["files"]}
style_map = dict(line.split(" -> ", 1) for line in (theme / "styles/source-map.txt").read_text(encoding="utf-8").splitlines() if " -> " in line)
variations = sorted(path.relative_to(theme).as_posix() for path in (theme / "styles").glob("*.json"))
resources = []
for item in sorted(manifest["files"], key=lambda item: item["path"]):
    source = item["path"]
    entry = {"source": source, "sourceSha256": item["sha256"], "sourceBytes": item["size"]}
    if source.rsplit(".", 1)[0] in patterns:
        outputs, method = [patterns[source.rsplit(".", 1)[0]]], "native-block-tree"
        entry["detailKey"] = source.rsplit(".", 1)[0]
    elif source.startswith(("assets/fonts/", "assets/images/")):
        outputs, method = [source], "copied-byte-for-byte"
        entry["publicUrl"] = report["resourceRoot"] + "/" + source.removeprefix("assets/")
    elif source in style_map:
        detail = style_map[source]
        if detail.startswith("styles/"):
            outputs, method = [detail], "selectable-style"
        else:
            outputs, method = ["theme.json", *variations], "compiled-block-or-section-style"
        entry["mappingDetail"] = detail
    elif source == "assets/css/editor-style.css":
        outputs, method = ["assets/editor.css"], "compiled-editor-css"
    elif source in ("style.css", "style.min.css"):
        outputs, method = ["assets/main.css", "assets/editor.css"], "compiled-stylesheet"
        if source == "style.min.css":
            entry["note"] = "未重复读取压缩副本；生成器以 style.css 为源。"
    elif source == "theme.json":
        outputs, method = ["theme.json", *variations, "assets/main.css", "assets/editor.css"], "native-theme-design"
    elif source == "readme.txt":
        outputs, method = ["UPSTREAM.txt"], "copied-byte-for-byte"
    elif source == "screenshot.png":
        outputs, method = ["assets/screenshot.png"], "copied-byte-for-byte"
    elif source == "functions.php":
        outputs, method = ["theme.json", "assets/main.css", "assets/editor.css", "patterns/binding-format.json"], "registration-adapted-no-php"
        entry["note"] = "九种文章形式、对勾列表样式与样板分类由原生清单及 CSS 登记。格式绑定使用当前文章，导出时恢复原版声明。"
    elif source in ("contributing.txt", "package.json", "package-lock.json"):
        outputs, method = [], "upstream-development-only"
        entry["note"] = "上游贡献或构建输入，不属于本站运行时；来源及哈希保留于清单。"
    else:
        raise ValueError("资源没有去向说明：" + source)
    for output in outputs:
        if not (theme / output).is_file():
            raise FileNotFoundError(output)
    if method == "copied-byte-for-byte":
        if hashlib.sha256((theme / outputs[0]).read_bytes()).hexdigest() != item["sha256"]:
            raise ValueError("复制资源哈希不同：" + source)
    entry.update(outputs=outputs, method=method)
    resources.append(entry)
report["reportSchemaVersion"] = 1
report["upstreamArchive"] = {"url": "https://downloads.wordpress.org/theme/twentytwentyfive.1.5.zip", "sha256": manifest["archiveSha256"], "manifest": "upstream-manifest.json"}
report["pathBases"] = {"source": "上游 twentytwentyfive/", "output": "输出主题 twentytwentyfive/", "detailKey": "files[].source"}
report["resourceMappingCounts"] = dict(sorted(Counter(item["method"] for item in resources).items()))
report["resourceMappings"] = resources
text = json.dumps(report, ensure_ascii=False, indent=2) + "\n"
if re.search(r"(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\[^\\]", text):
    raise ValueError("报告含机器绝对路径")
(theme / "port-report.json").write_text(text, encoding="utf-8", newline="\n")
print(f"Preserved {len(report['files'])} conversion records; mapped {len(resources)} upstream resources.")
'@ | python -
```
