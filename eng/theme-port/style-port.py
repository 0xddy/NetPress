#!/usr/bin/env python3
"""将 Twenty Twenty-Five 1.5 的设计资源确定性转换为 NetPress 原生主题。

用法：python eng/theme-port/style-port.py <sourceDir> <outputThemeDir>
只读取上游资源；字体和图片由主题打包步骤复制。本文件不执行网络请求。
32 个样式来源全部检查：23 个可选风格、5 个区段、4 个区块样式。
原生扁平属性交给全局样式编译器；嵌套元素、状态、区块变体、双色滤镜
及 CSS 选择器补充放在随风格切换的 styles.css，不写死在 main.css。
"""

from __future__ import annotations

import argparse
import copy
import json
import re
from pathlib import Path
from urllib.parse import quote


THEME_ID = "twentytwentyfive"
ASSET_ROOT = f"/_themes/{THEME_ID}/current/"
BLOCK_CLASSES = {
    "avatar": ["np-block-avatar"],
    "button": ["np-button", "np-block-button"],
    "buttons": ["np-buttons", "np-block-buttons"],
    "code": ["np-block-code"],
    "column": ["np-column"],
    "columns": ["np-columns"],
    "group": ["np-group"],
    "cover": ["np-cover"],
    "heading": ["np-block-heading"],
    "image": ["np-image"],
    "list": ["np-block-list"],
    "loginout": ["np-block-loginout"],
    "navigation": ["np-navigation"],
    "paragraph": ["np-block-paragraph"],
    "post-author": ["np-post-author"],
    "post-author-name": ["np-post-author-name"],
    "post-comments-form": ["np-post-comments-form", "np-block-post-comments-form"],
    "post-date": ["np-post-date"],
    "post-featured-image": ["np-post-featured-image"],
    "post-navigation-link": ["np-block-post-navigation-link"],
    "post-terms": ["np-post-terms"],
    "post-title": ["np-post-title"],
    "pullquote": ["np-block-pullquote"],
    "query-pagination": ["np-query-pagination"],
    "query-title": ["np-block-query-title"],
    "quote": ["np-block-quote"],
    "search": ["np-block-search"],
    "separator": ["np-separator", "np-block-separator"],
    "site-logo": ["np-site-logo"],
    "site-tagline": ["np-site-tagline"],
    "site-title": ["np-site-title"],
    "term-description": ["np-term-description", "np-block-term-description"],
    "comment-author-name": ["np-comment-author-name", "wp-block-comment-author-name"],
    "comment-content": ["np-comment-content", "wp-block-comment-content"],
    "comment-date": ["np-comment-date", "wp-block-comment-date"],
    "comment-edit-link": ["np-comment-edit-link", "wp-block-comment-edit-link"],
    "comment-reply-link": ["np-comment-reply-link", "wp-block-comment-reply-link"],
    "comments-pagination": ["np-comments-pagination", "wp-block-comments-pagination"],
    "comments-pagination-next": ["wp-block-comments-pagination-next"],
    "comments-pagination-numbers": ["wp-block-comments-pagination-numbers"],
    "comments-pagination-previous": ["wp-block-comments-pagination-previous"],
}
ELEMENTS = {
    "link": ["a:where(:not(.np-button):not(.np-block-button):not(.wp-element-button))"],
    "heading": ["h1", "h2", "h3", "h4", "h5", "h6"],
    **{f"h{i}": [f"h{i}"] for i in range(1, 7)},
    "button": [".np-button", ".np-block-button", ".wp-element-button", "input[type=submit]"],
    "caption": ["figcaption", "caption"],
    "cite": ["cite"],
    "code": ["code"],
}
CSS_NAMES = {
    "background": "background-color", "text": "color", "gradient": "background-image",
    "fontFamily": "font-family", "fontSize": "font-size", "fontWeight": "font-weight",
    "fontStyle": "font-style", "letterSpacing": "letter-spacing", "lineHeight": "line-height",
    "textDecoration": "text-decoration", "textTransform": "text-transform",
    "textAlign": "text-align", "writingMode": "writing-mode",
}
SOURCE_GROUPS = {"global": 8, "colors": 8, "typography": 7, "sections": 5, "blocks": 4}
# StyleCss 可直接编译的 CSS 属性及已经使用相同原生选择器的区块。
NATIVE_PROPERTIES = set(CSS_NAMES.values()) | {
    "border", "border-top", "border-right", "border-bottom", "border-left",
    "border-color", "border-width", "border-style", "border-radius", "padding",
    "margin", "gap", "max-width", "opacity", "box-shadow",
}
NATIVE_BLOCKS = {
    "core/paragraph", "core/heading", "core/list", "core/quote", "core/code",
    "core/buttons", "core/button", "core/separator", "core/group", "core/columns",
    "core/column", "core/query-pagination", "core/post-author-name", "core/post-date",
    "core/post-featured-image", "core/avatar", "core/navigation",
}
NATIVE_SPACING_BLOCKS = {"core/paragraph", "core/heading", "core/list", "core/quote", "core/code", "core/button"}
BUTTON_VARIANT_PROPERTIES = {
    "color", "background-color", "border-color", "border-width", "border-style", "box-shadow",
    "padding-top", "padding-right", "padding-bottom", "padding-left",
}


def read_json(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def merge(base, overlay):
    """同 NetPress：对象深合并，具有 slug 的数组逐项合并。"""
    if isinstance(base, dict) and isinstance(overlay, dict):
        result = copy.deepcopy(base)
        for key, value in overlay.items():
            result[key] = merge(result[key], value) if key in result else copy.deepcopy(value)
        return result
    if isinstance(base, list) and isinstance(overlay, list) and all(
        isinstance(item, dict) and "slug" in item for item in base + overlay
    ):
        result = copy.deepcopy(base)
        for item in overlay:
            index = next((i for i, old in enumerate(result) if old["slug"] == item["slug"]), None)
            if index is None:
                result.append(copy.deepcopy(item))
            else:
                result[index] = merge(result[index], item)
        return result
    return copy.deepcopy(overlay)


def value(raw) -> str:
    text = str(raw)
    text = re.sub(r"var:preset\|([a-z-]+)\|([a-z0-9-]+)", r"var(--np-\1-\2)", text)
    text = re.sub(r"var:custom\|([a-z0-9|-]+)", lambda m: "var(--np-custom-" + m[1].replace("|", "-") + ")", text)
    text = re.sub(r"--wp--preset--([a-z-]+)--([a-z0-9-]+)", r"--np-\1-\2", text)
    text = text.replace("--wp--style--global--wide-size", "--np-layout-wide")
    text = text.replace("--wp--style--global--content-size", "--np-layout-content")
    text = re.sub(r"--wp--custom--([a-z0-9-]+)", lambda m: "--np-custom-" + m[1].replace("--", "-"), text)
    return text


def font_family(raw: str) -> str:
    # 上游字体不包含中文字形，保留西文字体优先并补充明确的中文回退。
    if raw.endswith("monospace"):
        return raw[:-9] + '"Sarasa Mono SC", "Microsoft YaHei", monospace'
    if raw.endswith("sans-serif"):
        return raw[:-10] + '"PingFang SC", "Microsoft YaHei", "Noto Sans CJK SC", sans-serif'
    if raw.endswith("serif"):
        return raw[:-5] + '"Songti SC", "Noto Serif CJK SC", "SimSun", serif'
    return raw


def fluid_size(item: dict, settings: dict) -> str:
    fluid = item.get("fluid")
    if not isinstance(fluid, dict):
        return item["size"]
    def rem(size):
        match = re.fullmatch(r"([0-9.]+)(rem|em|px)", size)
        if not match:
            raise ValueError(f"不支持的流式字号：{size}")
        return float(match[1]) / (16 if match[2] == "px" else 1)
    minimum, maximum = rem(fluid["min"]), rem(fluid["max"])
    viewport = settings.get("typography", {}).get("fluid")
    viewport = viewport if isinstance(viewport, dict) else {}
    # 原版优先以宽幅布局的宽度为上限，未声明时才使用 1600px。
    lower = rem(viewport.get("minViewportWidth", "320px"))
    upper = rem(viewport.get("maxViewportWidth", settings.get("layout", {}).get("wideSize", "1600px")))
    factor = round((maximum - minimum) * 100 / (upper - lower), 3) or 1
    return f"clamp({minimum:g}rem, {minimum:g}rem + ((1vw - {round(lower / 100, 3):g}rem) * {factor:g}), {maximum:g}rem)"


def settings_native(source: dict) -> dict:
    result = copy.deepcopy(source)
    if source.get("appearanceTools"):
        # 上游纵向页眉使用 sticky；将已有原生能力显式登记到主题设置。
        result.setdefault("position", {}).setdefault("sticky", True)
    for key in ("appearanceTools", "useRootPaddingAwareAlignments", "custom"):
        result.pop(key, None)
    for item in result.get("color", {}).get("palette", []):
        item["value"] = value(item.pop("color"))
    typography = result.get("typography", {})
    for item in typography.get("fontFamilies", []):
        item["value"] = font_family(item.pop("fontFamily"))
        item.pop("fontFace", None)
    for item in typography.get("fontSizes", []):
        item["value"] = fluid_size(item, source)
        item.pop("size", None)
        item.pop("fluid", None)
    for item in result.get("spacing", {}).get("spacingSizes", []):
        item["value"] = item.pop("size")
    return result


def block_selectors(name: str) -> list[str]:
    slug = name.removeprefix("core/")
    if slug not in BLOCK_CLASSES:
        raise ValueError(f"未核对渲染器的区块：{name}")
    return ["." + item for item in BLOCK_CLASSES[slug]]


def declarations(node: dict) -> dict[str, str]:
    result = {}
    for section in ("color", "typography"):
        for key, raw in node.get(section, {}).items():
            if key not in CSS_NAMES:
                raise ValueError(f"未知设计属性：{section}.{key}")
            result[CSS_NAMES[key]] = value(raw)
    for key, raw in node.get("spacing", {}).items():
        if key == "blockGap":
            result["--np-child-block-gap"] = value(raw)
            result["gap"] = value(raw)
        elif key in ("padding", "margin"):
            if isinstance(raw, dict):
                for side, size in raw.items():
                    result[f"{key}-{side}"] = value(size)
            else:
                result[key] = value(raw)
        else:
            raise ValueError(f"未知间距属性：{key}")
    for key, raw in node.get("border", {}).items():
        if isinstance(raw, dict):
            for prop, size in raw.items():
                result[f"border-{key}-{prop}"] = value(size)
        else:
            result["border-" + ("radius" if key == "radius" else key)] = value(raw)
    for key, raw in node.get("outline", {}).items():
        result["outline-" + key] = value(raw)
    if "shadow" in node:
        result["box-shadow"] = value(node["shadow"])
    return result


def flat(node: dict) -> dict:
    """原生编辑器识别的样式属性；嵌套规则由 styles.css 处理。"""
    names = {v: k for k, v in CSS_NAMES.items()}
    names.update({"color": "color", "background-color": "background", "box-shadow": "boxShadow"})
    result = {}
    for prop, raw in declarations(node).items():
        if prop.startswith("--") or prop.startswith("outline-"):
            continue
        key = names.get(prop) or re.sub(r"-([a-z])", lambda m: m[1].upper(), prop)
        result[key] = raw
    if "blockGap" in node.get("spacing", {}):
        result["blockGap"] = value(node["spacing"]["blockGap"])
    return result


def native_styles(source: dict) -> dict:
    result = {}
    for key in ("color", "typography"):
        if key in source:
            result[key] = {name: value(raw) for name, raw in source[key].items()}
    if "blockGap" in source.get("spacing", {}):
        result["spacing"] = {"blockGap": value(source["spacing"]["blockGap"])}
    result["elements"] = {name: flat(node) for name, node in sorted(source.get("elements", {}).items(), key=lambda item: (item[0] != "heading", item[0]))}
    result["blocks"] = {name: flat(node) for name, node in source.get("blocks", {}).items()}
    for name, node in source.get("blocks", {}).items():
        # 文本渲染器仅给非空全局区块样式注入 np-block-*；保留复杂规则
        # 的描述，使 CSS-only 的 list / paragraph 也能取得同一作用域类。
        if not result["blocks"][name] and node:
            result["blocks"][name]["css"] = custom_css(node.get("css", ""), block_selectors(name)) or "/* Nested element rules are compiled in styles.css. */"
    # 元素按钮在 WordPress 同时涵盖 a 和 button；NetPress 的元素映射不含
    # np-button。把继承后的默认值放入原生区块层，后台区块样式仍能覆盖。
    result["blocks"]["core/button"] = {
        key: ("var(" + button_variable(css_property(key)) + ")" if css_property(key) in BUTTON_VARIANT_PROPERTIES else raw)
        for key, raw in button_defaults(source).items()
    }
    return result


def css_property(key: str) -> str:
    return {"background": "background-color", "backgroundColor": "background-color"}.get(key) or re.sub(r"[A-Z]", lambda m: "-" + m[0].lower(), key)


def button_variable(prop: str) -> str:
    # 间距变量使用原生允许的 spacing 命名域，使 StyleCss 的侧边属性校验通过。
    prefix = "spacing" if prop.startswith(("padding-", "margin-")) else "color" if prop in ("color", "background-color", "border-color") else "font-size" if prop == "font-size" else "font-family" if prop == "font-family" else "tt5-button"
    return f"--np-{prefix}-tt5-button-{prop}" if prefix != "tt5-button" else f"--np-tt5-button-{prop}"


def button_defaults(source: dict) -> dict:
    return {
        "fontFamily": "inherit", "lineHeight": "inherit", "borderStyle": "solid",
        "borderWidth": "0", "borderRadius": "9999px", "borderColor": "currentColor", "boxShadow": "none",
        **flat(source.get("elements", {}).get("button", {})),
        **flat(source.get("blocks", {}).get("core/button", {})),
    }


def button_properties(props: dict) -> dict:
    # 字号、字重、字体等没有按钮局部变体的属性保持原生扁平值；不重复写入
    # CSS 以保证用户全局应用覆盖。outline 是原生面板不编辑的焦点样式。
    return {(prop if prop.startswith("outline-") else button_variable(prop)): raw for prop, raw in props.items() if prop in BUTTON_VARIANT_PROPERTIES or prop.startswith("outline-")}


def rule(selectors: list[str], props: dict) -> str:
    return ",".join(selectors) + "{" + ";".join(k + ":" + v for k, v in props.items()) + "}\n" if props else ""


def descendants(parents: list[str] | None, children: list[str]) -> list[str]:
    return [p + " " + c for p in parents for c in children] if parents else children


def selector_parts(text: str) -> list[str]:
    # 不把 :is()、:where()、属性选择器内部的逗号当作选择器分隔符。
    depth, start, parts = 0, 0, []
    for i, char in enumerate(text):
        if char in "([":
            depth += 1
        elif char in ")]":
            depth -= 1
        elif char == "," and depth == 0:
            parts.append(text[start:i].strip())
            start = i + 1
    return parts + [text[start:].strip()]


def remap_selector(selector: str) -> str:
    special = {
        "wp-site-blocks": "tt5-site",
        "wp-block-button__link": "np-button",
        "wp-block-navigation-item__content": "np-navigation-item__content",
        "wp-block-navigation__submenu-container": "np-navigation__submenu-list",
        "wp-block-navigation-submenu": "np-navigation-submenu",
        "wp-block-navigation-item": "np-navigation-item",
    }
    def replace(match):
        name = match[1]
        if name in special:
            return "." + special[name]
        slug = name.removeprefix("wp-block-")
        if slug in BLOCK_CLASSES:
            classes = block_selectors("core/" + slug)
            return classes[0] if len(classes) == 1 else ":is(" + ",".join(classes) + ")"
        return match[0]
    return re.sub(r"\.([a-z][a-z0-9_-]*)", replace, selector)


def custom_css(text: str, parents: list[str] | None = None, button=False) -> str:
    text = re.sub(r"/\*.*?\*/", "", text, flags=re.S)
    if "{" not in text and text.strip():
        if not parents:
            raise ValueError("根 CSS 不能只包含声明")
        return ",".join(parents) + "{" + value(text.strip()) + "}\n"
    output = []
    for match in re.finditer(r"([^{}]+)\{([^{}]*)\}", text):
        selectors = []
        for item in selector_parts(match[1]):
            item = remap_selector(item)
            if parents:
                for parent in parents:
                    # WP button variation CSS names its link descendant; NetPress
                    # places the variation on the actionable link itself.
                    if item.startswith(".np-button") and any("np-button" in p for p in parents):
                        selectors.append(parent + item[len(".np-button"):])
                    else:
                        selectors.append(item.replace("&", parent) if "&" in item else parent + " " + item)
            else:
                selectors.append(item)
        body = value(match[2].strip())
        if button:
            body = re.sub(r"(^|;)\s*([a-z-]+)\s*:", lambda m: m[1] + button_variable(m[2]) + ":", body)
        output.append(",".join(selectors) + "{" + body + "}\n")
    return "".join(output)


def duotone_filter(slug: str, settings: dict) -> str:
    preset = next((item for item in settings.get("color", {}).get("duotone", []) if item["slug"] == slug), None)
    if not preset:
        raise ValueError(f"双色滤镜未找到：{slug}")
    colors = preset["colors"]
    if len(colors) != 2 or any(not re.fullmatch(r"#[0-9a-fA-F]{6}", color) for color in colors):
        raise ValueError(f"不支持的双色滤镜：{colors}")
    channels = []
    for index, channel in enumerate("RGB"):
        values = " ".join(f"{int(color[1 + index * 2:3 + index * 2], 16) / 255:.8f}" for color in colors)
        channels.append(f'<feFunc{channel} type="table" tableValues="{values}"/>')
    svg = '<svg xmlns="http://www.w3.org/2000/svg"><filter id="duotone" color-interpolation-filters="sRGB"><feColorMatrix type="matrix" values=".299 .587 .114 0 0 .299 .587 .114 0 0 .299 .587 .114 0 0 0 0 0 1 0"/><feComponentTransfer>' + "".join(channels) + '</feComponentTransfer></filter></svg>'
    return 'url("data:image/svg+xml,' + quote(svg, safe="") + '#duotone")'


def compile_node(node: dict, selectors: list[str], settings: dict, root=False, native=None, button=False) -> str:
    supported = {"color", "typography", "spacing", "border", "outline", "shadow", "filter", "elements", "blocks", "variations", "css"}
    unknown = set(node) - supported - {key for key in node if key.startswith(":")}
    if unknown:
        raise ValueError(f"未处理的样式字段：{sorted(unknown)}")
    props = declarations(node)
    if root:
        for section in ("color", "typography"):
            for key in node.get(section, {}):
                props.pop(CSS_NAMES[key], None)
        for key in ("--np-style-block-gap", "--np-child-block-gap", "gap"):
            props.pop(key, None)
    elif native:
        compiled = set(NATIVE_PROPERTIES)
        if native == "core/quote":
            compiled.add("--np-child-block-gap")
        if native in NATIVE_SPACING_BLOCKS:
            compiled.update(f"{kind}-{side}" for kind in ("margin", "padding") for side in ("top", "right", "bottom", "left"))
            compiled.update(f"border-{side}-{kind}" for side in ("top", "right", "bottom", "left") for kind in ("color", "style", "width"))
        props = {key: raw for key, raw in props.items() if key not in compiled}
    if button:
        props = button_properties(props)
    output = rule(selectors, props)
    if "filter" in node:
        raw = node["filter"]["duotone"]
        slug = raw.removeprefix("var:preset|duotone|")
        output += rule(descendants(selectors, ["img", "video"]), {"filter": duotone_filter(slug, settings)})
    if node.get("css"):
        output += custom_css(node["css"], None if root else selectors, button=button)
    for state, style in node.items():
        if state.startswith(":"):
            output += compile_node(style, [s + state for s in selectors], settings, button=button)
    # heading 先、h1–h6 后，避免 heading 的通用属性覆盖各层级特定值。
    for element, style in sorted(node.get("elements", {}).items(), key=lambda item: (item[0] != "heading", item[0])):
        targets = descendants(None if root else selectors, ELEMENTS[element])
        # 状态与区段是显式设计覆盖；只有顶层普通元素的默认值去重。
        if element == "button":
            # 表单按钮继续使用元素样式；区块按钮通过变量继承，用户在原生
            # 全局应用中写入实际属性后，不再被主题变体或区段默认值压住。
            button_targets = descendants(None if root else selectors, [".np-button", ".np-block-button"])
            output += compile_node(style, button_targets, settings, button=True)
            targets = descendants(None if root else selectors, [".wp-element-button", "input[type=submit]"])
            if root:
                targets = [":where(" + ",".join(targets) + ")"]
        output += compile_node(style, targets, settings, native=("element" if root and element != "button" else None))
    for block, style in node.get("blocks", {}).items():
        targets = descendants(None if root else selectors, block_selectors(block))
        output += compile_node(style, targets, settings, native=(block if root and block in NATIVE_BLOCKS else None))
        if root and block in ("core/comment-author-name", "core/comment-content"):
            spacing = declarations(style)
            # 原版主题间距由显式组间距、首尾子项规则和作者区块间距覆盖。
            flow = {}
            if "margin-top" in spacing:
                flow["margin-top"] = f"var(--np-parent-flow-margin-start,var(--np-flow-first-child-margin,{spacing['margin-top']}))"
            if "margin-bottom" in spacing:
                flow["margin-bottom"] = f"var(--np-parent-flow-margin-end,var(--np-flow-last-child-margin,{spacing['margin-bottom']}))"
            output += rule([":where(.is-layout-flow,.is-layout-constrained)>" + target for target in targets], flow)
    if not root:
        for name, style in node.get("variations", {}).items():
            output += compile_node(style, [s + ".is-style-" + name for s in selectors], settings, button=(button or native == "core/button"))
    return output


def custom_properties(settings: dict) -> str:
    result = {}
    def visit(node, prefix):
        for key, raw in node.items():
            if isinstance(raw, dict):
                visit(raw, prefix + key + "-")
            else:
                result[prefix + key] = value(raw)
    visit(settings.get("custom", {}), "--np-custom-")
    return rule([":root"], result)


def compile_styles(document: dict, block_styles: list[dict]) -> dict:
    source, settings = document["styles"], document["settings"]
    result = native_styles(source)
    button_values = {button_variable(css_property(key)): raw for key, raw in button_defaults(source).items() if css_property(key) in BUTTON_VARIANT_PROPERTIES}
    css = custom_properties(settings) + rule([":where(.np-button,.np-block-button)"], button_values) + compile_node(source, ["body"], settings, root=True)
    # 每个整体/配色/字体变体都包含基础区段规则及该变体的覆盖。
    # styles.css 是字符串替换而非追加，不能依赖上一个风格留下基础 CSS。
    for block_style in block_styles:
        slug = block_style["slug"]
        style = merge(block_style["styles"], source.get("variations", {}).get(slug, {}))
        # 段落/标题在无直接全局样式时不会带 np-block-*，作者样式类始终存在。
        selectors = [".is-style-" + slug] if slug.startswith("text-") else [s + ".is-style-" + slug for block in block_style["blockTypes"] for s in block_selectors(block)]
        css += f"/* {block_style['source']} */\n" + compile_node(style, selectors, settings)
    # 填充按钮与轮廓按钮的主题默认值；作者局部样式仍优先。
    css += rule([".np-button.is-style-outline", ".np-block-button.is-style-outline"], button_properties({"background-color": "transparent", "color": "currentColor", "border-style": "solid"}))
    for name, style in source.get("blocks", {}).get("core/button", {}).get("variations", {}).items():
        css += compile_node(style, [s + ".is-style-" + name for s in block_selectors("core/button")], settings, button=True)
    result["css"] = css
    return result


def font_faces(documents: list[dict], source: Path) -> str:
    faces = {}
    for document in documents:
        for family in document.get("settings", {}).get("typography", {}).get("fontFamilies", []):
            for face in family.get("fontFace", []):
                urls = []
                for src in face["src"]:
                    relative = src.removeprefix("file:./")
                    if not (source / relative).is_file():
                        raise FileNotFoundError(source / relative)
                    output_path = relative.removeprefix("assets/")
                    urls.append(f'url("{ASSET_ROOT}{output_path}") format("woff2")')
                declaration = rule(["@font-face"], {
                    "font-family": face["fontFamily"], "font-style": face["fontStyle"],
                    "font-weight": face["fontWeight"], "font-display": "swap", "src": ",".join(urls),
                })
                faces[declaration] = declaration
    return "".join(sorted(faces))


BASE_CSS = """/* 布局和可访问性基线；设计值由可切换的 theme styles 提供。 */
body{margin:0;box-sizing:border-box;overflow-wrap:break-word}
*,*::before,*::after{box-sizing:inherit}
:where(:not(.is-layout-flow):not(.is-layout-constrained))>:where(h1,h2,h3,h4,h5,h6,p,blockquote,figure){margin-block-start:0;margin-block-end:0}
.np-comment-content>p{margin-block:revert}
:where(.np-query-no-results)>p{margin-block:1em}
:where(.np-post-content)>*+*{margin-block-start:var(--np-style-block-gap,1.2rem)}
.np-post-content:where(body:not(.singular) *,:not(.is-layout-flow,.is-layout-constrained))>:where(:not(.alignfull):not(.alignwide)){max-width:var(--np-layout-content);margin-inline:auto}
.np-post-content:where(body:not(.singular) *,:not(.is-layout-flow,.is-layout-constrained))>.alignwide{max-width:var(--np-layout-wide);margin-inline:auto}
.np-post-content>.alignfull{max-width:none}
/* 在根解析相对长度，子块外扩使用同一组实际留白。 */
@property --np-tt5-root-padding-left{syntax:"<length-percentage>";inherits:true;initial-value:0px}
@property --np-tt5-root-padding-right{syntax:"<length-percentage>";inherits:true;initial-value:0px}
body{
  --np-tt5-root-padding-left:var(--np-layout-padding-left-offset,var(--np-layout-padding-left,var(--np-spacing-50)));
  --np-tt5-root-padding-right:var(--np-layout-padding-right-offset,var(--np-layout-padding-right,var(--np-spacing-50)));
  --np-parent-padding-left:var(--np-tt5-root-padding-left);
  --np-parent-padding-right:var(--np-tt5-root-padding-right);
}
:where(.site-header,.site-footer,:is(#main,.np-template-main)){width:100%;max-width:none}
:is(#main,.np-template-main){margin-block-start:0}
:is(#main,.np-template-main)>.alignfull{width:calc(100% + var(--np-tt5-root-padding-left) + var(--np-tt5-root-padding-right));max-width:none;margin-left:calc(-1 * var(--np-tt5-root-padding-left));margin-right:calc(-1 * var(--np-tt5-root-padding-right))}
.np-post-date{opacity:1}
.np-image figcaption,.np-gallery figcaption{font-size:var(--np-font-size-small);opacity:1}
.np-block-table{box-sizing:content-box}
.np-block-table>table{box-sizing:border-box}
.np-block-table>figcaption{margin-block-start:0;opacity:1}
:is(.is-layout-grid,.is-layout-flex)>.np-image:where(:not([class*="has-margin-bottom-"])){margin-block-end:0}
.np-image.is-resized:is(.alignleft,.alignright){max-width:100%}
@media(min-width:782px){.np-columns>.np-column.np-has-inline-padding[style*="flex-basis:"]{box-sizing:content-box}}
.np-group.is-layout-flex>.alignwide{margin-inline:0}
.np-column{word-break:break-word;overflow-wrap:break-word}
.np-cover:is(.has-position-top-center,.has-position-bottom-center)>.np-cover__inner.is-layout-constrained{width:100%}
:where(.np-button,.np-block-button,.wp-element-button){border-radius:9999px;cursor:pointer;text-align:center}
.np-button-box{max-width:100%}
.np-block-pullquote{margin-inline:0;text-align:center}
.np-block-pullquote blockquote{margin-inline:0}
.np-block-quote cite,.np-block-pullquote cite{display:block}
.np-block-quote cite{white-space:pre-line}
.np-block-code>code{display:block;margin:0;padding:0;background:none;font:inherit;overflow-wrap:break-word;white-space:break-spaces;direction:ltr;text-align:initial}
ul.is-style-checkmark-list{list-style-type:"\u2713"}
ul.is-style-checkmark-list li{padding-inline-start:1ch}
.skip-link{position:absolute;margin:-1px;border:0;word-wrap:normal;word-break:normal}
.skip-link:not(:focus){width:1px;height:1px;overflow:hidden;clip-path:inset(50%);padding:0}
.skip-link:focus{display:block;inset-block-start:5px;inset-inline-start:5px;z-index:100000;padding:15px 23px 14px;background:#eee;color:#444;font-size:1em;line-height:normal;text-decoration:none}
.np-navigation__list>.np-navigation-item>.np-navigation-item__content{display:block}
/* 桌面独立子菜单箭头按原版图标宽度占位。 */
@media(min-width:600px){
  .np-navigation>.np-navigation__list .np-navigation__toggle:not([hidden],[data-trigger="click"],[data-indicator="none"],.np-navigation__dialog *){min-width:.6em;min-height:.6em}
}
"""


def manifest(base: dict, block_styles: list[dict]) -> dict:
    declarations_by_block = {"core/list": [{"name": "checkmark-list", "label": "复选标记"}]}
    labels = {"text-display": "展示文字", "text-subtitle": "副标题", "text-annotation": "注释", "post-terms-1": "胶囊形状"}
    for block_style in block_styles:
        for block in block_style["blockTypes"]:
            declarations_by_block.setdefault(block, []).append({
                "name": block_style["slug"],
                "label": labels.get(block_style["slug"], "区段样式 " + block_style["slug"].split("-")[-1]),
            })
    parts = {item["name"]: item["title"] for item in base["templateParts"]}
    def select(options, default, label, group):
        return {"type": "select", "options": options, "default": default, "label": label, "group": group}
    return {
        "$schema": "https://netpress.dev/schemas/theme.v1.json",
        "id": THEME_ID, "name": "Twenty Twenty-Five for NetPress", "version": "1.0.36",
        "author": "WordPress contributors / NetPress", "authorUri": "https://wordpress.org/",
        "description": "由 Twenty Twenty-Five 1.5 移植，保留原版图案、版式、字体与配色。",
        "requires": {"netpress": ">=0.1.0"}, "supports": ["featured-image", "custom-logo"],
        "postFormats": ["aside", "audio", "chat", "gallery", "image", "link", "quote", "status", "video"],
        "menus": {"primary": "主导航", "footer": "页脚链接"}, "regions": parts,
        "regionDefaults": {name: "parts/" + name for name in parts},
        "patternCategories": {
            "banner": "Banners", "columns": "Columns", "text": "Text", "query": "Posts",
            "featured": "Featured", "call-to-action": "Call to action", "testimonials": "Testimonials",
            "services": "Services", "contact": "Contact", "about": "About", "gallery": "Gallery",
            "media": "Media", "posts": "Posts", "footer": "Footers", "header": "Headers",
            "navigation": "Navigation", "twentytwentyfive_page": "Pages",
            "twentytwentyfive_post-format": "Post formats",
        },
        "templates": {"custom": [
            {"name": "page-no-title", "title": "无标题页面", "for": ["page"]},
            {"name": "page-photo-blog", "title": "摄影博客页面", "for": ["page"]},
            {"name": "page-vertical-header-blog", "title": "纵向页眉页面", "for": ["page"]},
        ]},
        "blockStyles": declarations_by_block,
        "settings": settings_native(base["settings"]), "styles": compile_styles(base, block_styles),
        "options": {
            "blogLayout": select(["default", "text", "photo", "news", "news-grid", "news-sidebar", "vertical"], "default", "博客布局", "布局"),
            "articleLayout": select(["default", "left", "offset"], "default", "文章布局", "布局"),
            "headerStyle": select(["header", "header-large-title", "vertical-header"], "header", "页眉样式", "布局"),
            "footerStyle": select(["footer", "footer-columns", "footer-newsletter"], "footer", "页脚样式", "布局"),
            "showSidebar": {"type": "boolean", "default": False, "label": "默认文章显示侧栏", "group": "布局"},
        },
    }


def write(path: Path, content: str):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8", newline="\n")


def write_json(path: Path, document: dict):
    write(path, json.dumps(document, ensure_ascii=False, indent=2) + "\n")


SEARCH_CSS = """/* 搜索按钮沿用主题按钮间距，窄容器优先为输入框和按钮内容留出空间。 */
.np-block-search .wp-block-search__label{font-weight:inherit}
.np-block-search .wp-block-search__inside-wrapper>.wp-block-search__button{padding:1rem clamp(0px,(100% - 8rem) / 2,2.25rem);border-width:0}
.np-block-search.wp-block-search__icon-button .wp-block-search__button{padding-inline:clamp(0px,(100% - 6rem) / 2,2.25rem)}
.np-block-search.wp-block-search__icon-button.wp-block-search__searchfield-hidden .wp-block-search__button{padding-inline:clamp(0px,(100% - 1.5rem) / 2,2.25rem)}
.np-block-search .wp-block-search__inside-wrapper>.wp-block-search__input{min-width:0;padding-inline:clamp(0px,(100% - 3rem) / 2,1.5625rem)}
.np-block-search.wp-block-search__button-inside .wp-block-search__input{border-radius:3.125rem}
"""


FRONT_CSS = """/* 鼠标操作时隐藏正文和查询结果容器的焦点轮廓，保留键盘焦点提示。 */
body.np-twentytwentyfive :where(main,#main,.np-template-main,.np-post-template,.np-query)[tabindex="-1"]:focus:is(:not(:focus-visible),:root[data-np-pointer-focus] *){outline:none}
/* 原版的整页版式和页眉铺满视口，保留区块自己的内边距。 */
/* 已生成的样式变体仍含旧的 body 留白。 */
body.np-twentytwentyfive{
  padding-left:var(--np-tt5-root-padding-left);
  padding-right:var(--np-tt5-root-padding-right);
}
body{--np-post-template-gap:var(--np-style-block-gap,1.2rem)}
.np-twentytwentyfive>:is(#main,.np-template-main)>:is(.np-columns.is-tt5-vertical-layout,.is-tt5-left-header){width:calc(100% + var(--np-tt5-root-padding-left) + var(--np-tt5-root-padding-right));max-width:none;margin-left:calc(-1 * var(--np-tt5-root-padding-left));margin-right:calc(-1 * var(--np-tt5-root-padding-right))}
.np-twentytwentyfive .is-tt5-vertical-layout>.np-column{box-sizing:content-box}
/* 将 body 的横向留白移到地标内部，大标题组的底边也延伸至视口边缘。 */
.np-twentytwentyfive>:is(.site-header,.site-footer),
.np-twentytwentyfive>.site-header>.np-region-header-large-title>.np-group:not(.alignfull,.np-has-inline-padding):has(>.alignwide>.is-tt5-large-site-title),
.np-twentytwentyfive>:is(#main,.np-template-main)>:is(header,footer).np-group:not(.alignfull,.np-has-inline-padding,.is-tt5-left-header,.is-tt5-offset-header,.is-tt5-news-search-header){
  width:calc(100% + var(--np-tt5-root-padding-left) + var(--np-tt5-root-padding-right));
  max-width:none;
  margin-left:calc(-1 * var(--np-tt5-root-padding-left));
  margin-right:calc(-1 * var(--np-tt5-root-padding-right));
  padding-left:var(--np-tt5-root-padding-left);
  padding-right:var(--np-tt5-root-padding-right);
}
/* 共享区域内的全宽块跨出地标留白，同时在块内保留原有内容宽度。 */
.np-twentytwentyfive>:is(.site-header,.site-footer)>.np-region>.np-group.alignfull{
  width:calc(100% + var(--np-tt5-root-padding-left) + var(--np-tt5-root-padding-right));
  max-width:none;
  margin-left:calc(-1 * var(--np-tt5-root-padding-left));
  margin-right:calc(-1 * var(--np-tt5-root-padding-right));
}
.np-twentytwentyfive>:is(.site-header,.site-footer)>.np-region>.np-group.alignfull:where(:not(.np-has-inline-padding)){padding-left:var(--np-tt5-root-padding-left);padding-right:var(--np-tt5-root-padding-right)}
/* 列表页的页眉内组和主容器承接全局留白。 */
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>header.np-group.alignfull.is-layout-flow:not(.is-tt5-news-search-header)>.np-group.is-layout-constrained:not(.np-has-inline-padding){padding-left:var(--np-tt5-root-padding-left);padding-right:var(--np-tt5-root-padding-right)}
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.np-group.is-layout-constrained:not(.alignfull,.np-has-inline-padding):has(>.np-query),
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.is-tt5-news-layout:not(.alignfull){
  width:calc(100% + var(--np-tt5-root-padding-left) + var(--np-tt5-root-padding-right));
  max-width:none;
  margin-left:calc(-1 * var(--np-tt5-root-padding-left));
  margin-right:calc(-1 * var(--np-tt5-root-padding-right));
}
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.np-group.is-layout-constrained:not(.alignfull,.np-has-inline-padding):has(>.np-query),
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.is-tt5-news-layout.is-layout-constrained:not(.np-has-inline-padding){padding-left:var(--np-tt5-root-padding-left);padding-right:var(--np-tt5-root-padding-right)}
/* 普通新闻的全宽组跨出主容器留白；新闻网格由流式主容器的直属组各自留白。 */
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main))>main.is-tt5-news-layout.is-layout-constrained:not(.np-has-inline-padding)>.np-group.alignfull.is-layout-constrained{
  --np-parent-padding-left:var(--np-tt5-root-padding-left);
  --np-parent-padding-right:var(--np-tt5-root-padding-right);
}
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main))>main.is-tt5-news-layout.is-layout-constrained>.np-group.alignfull.is-layout-constrained:not(.np-has-inline-padding),
:where(.np-twentytwentyfive.home>:is(#main,.np-template-main))>main.is-tt5-news-layout.is-layout-flow>.np-group.is-layout-constrained:not(.np-has-inline-padding){padding-left:var(--np-tt5-root-padding-left);padding-right:var(--np-tt5-root-padding-right)}
:where(.np-twentytwentyfive.home>:is(#main,.np-template-main))>main.is-tt5-news-layout.is-layout-flow>.np-group.alignwide.is-layout-constrained{max-width:none}
/* 补齐页眉后的根间距，侧栏与网格的显式零值仍由区块自身提供。 */
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main))>main.is-tt5-news-layout:where(:not([class*="has-margin-top-"])),
main:where(.np-twentytwentyfive>:is(#main,.np-template-main)>.is-tt5-news-search-header+main:not([class*="has-margin-top-"])){margin-block-start:var(--np-style-block-gap,1.2rem)}
/* 全宽查询和文章正文跨出父容器留白，约束组与正文在各自内部留白。 */
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.np-group.is-layout-constrained:not(.alignfull,.np-has-inline-padding)>.np-query.alignfull,
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.np-group.is-layout-constrained:not(.alignfull,.np-has-inline-padding)>.np-query.alignfull>.np-post-template.alignfull>li>.np-group.alignfull.is-layout-constrained:not(.np-has-inline-padding)>.np-post-content.alignfull.is-layout-constrained{
  --np-parent-padding-left:var(--np-tt5-root-padding-left);
  --np-parent-padding-right:var(--np-tt5-root-padding-right);
}
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.np-group.is-layout-constrained:not(.alignfull,.np-has-inline-padding)>.np-query.alignfull>.np-group.is-layout-constrained:not(.np-has-inline-padding),
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.np-group.is-layout-constrained:not(.alignfull,.np-has-inline-padding)>.np-query.alignfull>.np-post-template.alignfull>li>.np-group.alignfull.is-layout-constrained:not(.np-has-inline-padding),
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.np-group.is-layout-constrained:not(.alignfull,.np-has-inline-padding)>.np-query.alignfull>.np-post-template.alignfull>li>.np-group.alignfull.is-layout-constrained>.np-post-content.alignfull.is-layout-constrained:not(.np-has-inline-padding){padding-left:var(--np-tt5-root-padding-left);padding-right:var(--np-tt5-root-padding-right)}
/* 流式查询不限制宽对齐分页外组，宽度由内层分页控制。 */
.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.np-group.is-layout-constrained:not(.alignfull,.np-has-inline-padding)>.np-query.alignfull.is-layout-flow>.np-group.alignwide.is-layout-constrained:not(.np-has-inline-padding){max-width:none}
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.np-group.is-layout-constrained:has(>.np-query))+footer:where(:not([class*="has-margin-top-"])),
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.is-tt5-news-layout)~footer:where(:not([class*="has-margin-top-"])),
:where(.np-twentytwentyfive:is(.home,.archive,.search,.error404)>:is(#main,.np-template-main)>.is-tt5-vertical-layout)+footer:where(:not([class*="has-margin-top-"])),
:where(.np-twentytwentyfive.error404>:is(#main,.np-template-main):has(>main.np-group))+footer:where(.site-footer:not([class*="has-margin-top-"])),
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main):has(>main.np-group.is-layout-constrained>.np-query))+footer:where(.site-footer:not([class*="has-margin-top-"])){margin-block-start:var(--np-style-block-gap,1.2rem)}
/* 单篇的主地标铺满视口，约束组在内部承接全局留白。 */
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main))>main.np-group:where(:not(.alignfull,.alignleft,.alignright)),
:where(.np-twentytwentyfive.error404>:is(#main,.np-template-main))>main.np-group:where(:not(.alignfull,.alignwide,.alignleft,.alignright,.aligncenter)){
  width:calc(100% + var(--np-tt5-root-padding-left) + var(--np-tt5-root-padding-right));
  max-width:none;
  margin-left:calc(-1 * var(--np-tt5-root-padding-left));
  margin-right:calc(-1 * var(--np-tt5-root-padding-right));
}
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main))>main.np-group:where(:not(.alignfull,.alignleft,.alignright,.np-has-inline-padding)),
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main)>main.is-layout-constrained)> .alignfull.is-layout-constrained:where(:not(.np-has-inline-padding)){padding-left:var(--np-tt5-root-padding-left);padding-right:var(--np-tt5-root-padding-right)}
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main)>main.is-layout-constrained:not(.alignfull,.np-has-inline-padding))> :is(.alignfull.is-layout-constrained,.np-post-content.alignfull),
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main)>main.is-layout-constrained:not(.alignfull)>.alignfull.is-layout-constrained:not(.np-has-inline-padding))>.alignfull.is-layout-constrained{
  --np-parent-padding-left:var(--np-tt5-root-padding-left);
  --np-parent-padding-right:var(--np-tt5-root-padding-right);
}
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main)>main.is-layout-flow:not(.alignfull,.np-has-inline-padding))> .np-post-content.is-layout-constrained:where(:not(.alignfull,.alignwide,.np-has-inline-padding)),
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main)>main.is-layout-flow.alignwide:not(.np-has-inline-padding))>.np-group.is-layout-constrained:where(:not(.np-has-inline-padding)){
  max-width:none;
  margin-left:calc(-1 * var(--np-tt5-root-padding-left));
  margin-right:calc(-1 * var(--np-tt5-root-padding-right));
  padding-left:var(--np-tt5-root-padding-left);
  padding-right:var(--np-tt5-root-padding-right);
}
/* 新闻页眉及原版页脚部件的根间距，摄影和纯文本的独立间隔块保留。 */
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main)>header:has(.is-tt5-large-site-title))+main:where(:not([class*="has-margin-top-"])),
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main)>:is(main,.is-tt5-vertical-layout))+footer:where(:not([class*="has-margin-top-"])),
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main):has(>main.np-group))+footer.site-footer:where(:not([class*="has-margin-top-"])){margin-block-start:var(--np-style-block-gap,1.2rem)}
/* 单篇与查询中的文章正文图像遵循原版流式间距。 */
:where(.np-twentytwentyfive.singular main :is(.is-layout-flow,.is-layout-constrained),.np-twentytwentyfive.singular main:is(.is-layout-flow,.is-layout-constrained),.np-twentytwentyfive main .np-query .np-post-content:is(.is-layout-flow,.is-layout-constrained))>figure:is(.np-image,.np-post-featured-image):where(:not(:first-child,[class*="has-margin-top-"])){margin-block-start:var(--np-parent-block-gap,var(--np-style-block-gap,1.2rem))}
:where(.np-twentytwentyfive.singular main :is(.is-layout-flow,.is-layout-constrained),.np-twentytwentyfive.singular main:is(.is-layout-flow,.is-layout-constrained),.np-twentytwentyfive main .np-query .np-post-content:is(.is-layout-flow,.is-layout-constrained))>figure:is(.np-image,.np-post-featured-image):where(:not([class*="has-margin-bottom-"])){margin-block-end:0}
/* 评论区沿用原版标题、字段和记住访客选项的自然间距。 */
:where(.np-twentytwentyfive.singular .np-block-comments)>h2{margin-block:.83em}
:where(.np-twentytwentyfive.singular .np-block-comments)>h3{margin-block:1em}
:where(.np-twentytwentyfive.singular .np-post-comments-form) h3.comment-reply-title{margin-block-start:1em}
:where(.np-twentytwentyfive.singular .np-post-comments-form) :where(.comment-form p,.comment-notes,.logged-in-as){margin-block:1em}
:where(.np-twentytwentyfive.singular .np-post-comments-form) .comment-form-cookies-consent{align-items:stretch}
:where(.np-twentytwentyfive.singular .np-post-comments-form) .comment-form-cookies-consent input[type=checkbox]{margin-block-start:.35em}
.np-twentytwentyfive .np-post-comments-form .form-submit input[type=submit]{border:0;font-family:inherit;font-weight:inherit;line-height:1.4}
/* 不叠列的音频样板在手机上仍留出整幅图和可见的播放器。 */
:where(.np-twentytwentyfive .np-audio:not(.alignleft,.alignright,.aligncenter,.alignwide,.alignfull)){margin-inline:0}
.np-twentytwentyfive .np-audio audio{min-width:0}
/* 隐藏侧栏部件的直属块在原版独立模板部件中流式排列。 */
:where(.np-twentytwentyfive.singular .is-tt5-inner-sidebar.is-layout-flow)>h2:first-child:where(:not([class*="has-margin-top-"])){margin-block-start:.83em}
:where(.np-twentytwentyfive.singular .is-tt5-inner-sidebar.is-layout-flow)>h2:where(:not([class*="has-margin-bottom-"])){margin-block-end:.83em}
:where(.np-twentytwentyfive.singular .is-tt5-inner-sidebar.is-layout-flow)>:is(.np-block-spacer,.np-query):where(:not([class*="has-margin-top-"])){margin-block-start:0}
.np-post-content>.post-password-form{max-inline-size:min(var(--np-parent-content,var(--np-layout-content)),100%)}
/* 全幅正文和嵌套约束组在自己的内容区域承接主题留白。 */
:is(.np-post-content.alignfull.is-layout-constrained,.np-post-content.is-layout-constrained .alignfull.is-layout-constrained):not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"]){padding-left:var(--np-tt5-root-padding-left);padding-right:var(--np-tt5-root-padding-right)}
:is(.np-post-content.alignfull.is-layout-constrained,.np-post-content.is-layout-constrained .alignfull.is-layout-constrained):not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"])>.alignfull,
:where(.np-twentytwentyfive.singular>:is(#main,.np-template-main)>main.is-layout-flow:not(.alignfull,.np-has-inline-padding))>.np-post-content.is-layout-constrained:where(:not(.alignfull,.alignwide,.np-has-inline-padding))>.alignfull{
	--np-parent-padding-left:var(--np-tt5-root-padding-left);
	--np-parent-padding-right:var(--np-tt5-root-padding-right);
}
:is(.np-post-content.alignfull.is-layout-constrained,.np-post-content.is-layout-constrained .alignfull.is-layout-constrained)>:where(:not(.alignfull,.alignwide,.alignleft,.alignright)){max-inline-size:min(var(--np-parent-content,var(--np-layout-content)),100%)}
:is(.np-post-content.alignfull.is-layout-constrained,.np-post-content.is-layout-constrained .alignfull.is-layout-constrained)>.alignwide{max-inline-size:min(var(--np-parent-wide,var(--np-layout-wide)),100%)}
/* 表格的内容宽度不含 figure 内边距；横向可用宽度包含内边距。 */
:is(.np-post-content.alignfull.is-layout-constrained,.np-post-content.is-layout-constrained .alignfull.is-layout-constrained)>.np-block-table:where(:not(.alignfull,.alignleft,.alignright)){
	--np-table-available:calc(100% - var(--np-table-padding-left,0px) - var(--np-table-padding-right,0px));
	max-inline-size:min(var(--np-parent-content,var(--np-layout-content)),var(--np-table-available));
}
:is(.np-post-content.alignfull.is-layout-constrained,.np-post-content.is-layout-constrained .alignfull.is-layout-constrained)>.np-block-table.alignwide{max-inline-size:min(var(--np-parent-wide,var(--np-layout-wide)),var(--np-table-available))}
.post-password-form>:is(p,.post-password-form-invalid-password)+p{margin-block-start:var(--np-style-block-gap,1.2rem)}
.post-password-form .wp-element-button{border:0;line-height:1.4}
/* 对齐宽度的标题在弹性组中由布局控制，展开的页眉约束组补上全局留白。 */
.np-twentytwentyfive .np-group.is-layout-flex>.np-post-title.alignwide{margin-inline:0}
.np-twentytwentyfive :is(.is-tt5-left-header,:is(.is-tt5-offset-header,.is-tt5-news-search-header)>.np-group.is-layout-constrained):where(:not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"])){padding-left:var(--np-tt5-root-padding-left);padding-right:var(--np-tt5-root-padding-right)}
.np-twentytwentyfive.error404>:is(#main,.np-template-main)>main.np-group,
.np-twentytwentyfive>:is(#main,.np-template-main)>:is(.is-tt5-left-header,.is-tt5-offset-header)+main{margin-block-start:var(--np-style-block-gap,1.2rem)}
/* 默认和纵向 404 的插图外不额外留白，列之间的距离由列间距控制。 */
.np-twentytwentyfive.error404>:is(#main,.np-template-main) main.np-group>.np-group>.np-columns>.np-column>figure.np-image{margin-block-end:0}
/* 404 插图的实际尺寸为 1048×1342，延迟解码时也为插图保留空间。 */
.np-twentytwentyfive.error404>:is(#main,.np-template-main) img[src$="/images/404-image.webp"]{inline-size:min(100%,1048px);aspect-ratio:524/671}
/* 摄影网格、新闻头条和纵向列表的直属特色图保留底边距，新闻嵌套特色图由父布局控制。 */
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main) main .np-post-template.is-layout-grid>li)>.np-post-featured-image:where(:not([class*="has-margin-bottom-"])),
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.is-tt5-news-layout .np-post-template>li)>.np-post-featured-image:where(:not([class*="has-margin-bottom-"])),
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>.is-tt5-vertical-layout main .np-post-template>li)>.np-post-featured-image:where(:not([class*="has-margin-bottom-"])){margin-block-end:1em}
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>main.is-tt5-news-layout .np-post-template>li :is(.is-layout-constrained,.is-layout-flow))>.np-post-featured-image:where(:not([class*="has-margin-bottom-"])),
:where(.np-twentytwentyfive.search>:is(#main,.np-template-main):has(>.is-tt5-news-search-header)>main:not(.is-tt5-news-layout) .np-post-template) .np-post-featured-image:where(:not([class*="has-margin-bottom-"])){margin-block-end:0}
/* 新闻归档、搜索和纵向列表沿用原版分栏后的流式间距。 */
:where(.np-twentytwentyfive:is(.archive,.search)>:is(#main,.np-template-main)>main.is-tt5-news-layout .np-post-template>li)>.np-columns:where(:not([class*="has-margin-bottom-"])),
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>.is-tt5-vertical-layout main .np-post-template>li)>.np-columns:where(:not([class*="has-margin-bottom-"])){margin-block-end:1.75em}
:where(.np-twentytwentyfive:is(.home,.archive,.search)>:is(#main,.np-template-main)>.is-tt5-vertical-layout main .np-post-template>li>.np-post-featured-image) img{inline-size:100%}
""" + SEARCH_CSS.replace(".np-block-search", ".np-twentytwentyfive .np-block-search") + """/* 默认覆盖层沿用原版黑白，作者模板自行定义颜色。 */
.np-twentytwentyfive .np-navigation>.np-navigation__dialog:not(:has(>.np-navigation__overlay-content)){background-color:var(--np-navigation-popup-background,var(--np-navigation-background,#fff));color:var(--np-navigation-popup-text,var(--np-navigation-text,#000))}
/* 仅给已展开的导航淡入；可见性和焦点仍由导航运行时管理。 */
@media(prefers-reduced-motion:no-preference){
	.np-twentytwentyfive .np-navigation>.np-navigation__dialog[open]{animation:tt5-navigation-fade-in 100ms ease-out}
	.np-twentytwentyfive .np-navigation>.np-navigation__list .np-navigation-submenu--interactive>.np-navigation__toggle[aria-expanded="true"]:not([hidden])+.np-navigation__submenu-list:not([hidden]){animation:tt5-navigation-fade-in 100ms linear}
}
@keyframes tt5-navigation-fade-in{from{opacity:0}to{opacity:1}}
"""


EDITOR_LAYOUT_CSS = """@property --npe-tt5-root-padding-left{syntax:"<length-percentage>";inherits:true;initial-value:0px}
@property --npe-tt5-root-padding-right{syntax:"<length-percentage>";inherits:true;initial-value:0px}
body{
  --npe-region-root-inset:clamp(30px,5cqw,50px);
  --npe-root-padding:var(--npe-region-root-inset);
  --npe-tt5-root-padding-left:var(--np-layout-padding-left-offset,var(--np-layout-padding-left,var(--npe-root-padding)));
  --npe-tt5-root-padding-right:var(--np-layout-padding-right-offset,var(--np-layout-padding-right,var(--npe-root-padding)));
  --npa-wp-canvas-title-size:var(--np-font-size-xx-large,48px);
  --npa-wp-canvas-content-width:var(--np-layout-content,645px);
  --npa-wp-canvas-wide-width:var(--np-layout-wide,1340px);
}
/* 普通画布的根有留白，设计流的横向留白仍由区块承接。 */
body:is(.npe-app__canvas:not([data-npe-flow-root])>.npe-app__frame>*){
  padding-left:var(--npe-tt5-root-padding-left);
  padding-right:var(--npe-tt5-root-padding-right);
}
body:is(.npe-app__canvas>.npe-app__frame>*):not(:where(.npe-app--navigation-overlay *)){
  padding-top:var(--np-layout-padding-top,0px);
}
body:is(.npe-app .npe-app__canvas>.npe-app__frame>*){
  padding-bottom:var(--np-layout-padding-bottom,var(--npe-tt5-canvas-bottom,40cqh));
}
body:where(.is-region-stage>.npe-app__frame>*){--npe-tt5-canvas-bottom:0px}
body:is(.npe-app__canvas:not([data-npe-flow-root])>.npe-app__frame>*)>.npe-doc>.alignfull{
  margin-left:calc(-1 * var(--npe-tt5-root-padding-left))!important;
  margin-right:calc(-1 * var(--npe-tt5-root-padding-right))!important;
}
body:is(.is-region-stage:not([data-npe-flow-root])>.npe-app__frame>*)>.npe-doc>.alignfull{
  width:calc(100% + var(--npe-tt5-root-padding-left) + var(--npe-tt5-root-padding-right));
}
body:where(.is-region-stage:not([data-npe-flow-root])>.npe-app__frame>*)>.npe-doc>.alignfull.is-layout-constrained:where(:not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"])),
body:where(.is-region-stage:not([data-npe-flow-root])>.npe-app__frame>*)>.npe-doc>.alignfull>.is-layout-constrained:where(:not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"])){
  padding-left:var(--npe-tt5-root-padding-left);
  padding-right:var(--npe-tt5-root-padding-right);
}
/* 站点设计的流式根由约束组承接主题留白，并保留作者设置的内边距。 */
:where([data-npe-flow-root="design"]>.npe-app__frame>.npe-canvas>.npe-doc) :where(.np-group.is-layout-constrained):not(
	.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"],
	.is-layout-constrained *,[data-template-part-inline] *
){
	padding-left:var(--npe-tt5-root-padding-left);
	padding-right:var(--npe-tt5-root-padding-right);
}
:where([data-npe-flow-root="design"]>.npe-app__frame>.npe-canvas>.npe-doc) :where(.np-group.is-layout-constrained):not(
	.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"],
	.is-layout-constrained *,[data-template-part-inline] *
)>.alignfull{
	--np-parent-padding-left:var(--npe-tt5-root-padding-left);
	--np-parent-padding-right:var(--npe-tt5-root-padding-right);
}
/* 独立正文画布的全幅块跨过画布留白。约束组为内部正文重新承接留白。 */
body:has(>.npe-app__title:not([hidden]))>.npe-doc>.alignfull{width:calc(100% + var(--npe-tt5-root-padding-left) + var(--npe-tt5-root-padding-right))}
body:has(>.npe-app__title:not([hidden]))>.npe-doc .alignfull.is-layout-constrained:not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"]){padding-left:var(--npe-tt5-root-padding-left);padding-right:var(--npe-tt5-root-padding-right)}
body:has(>.npe-app__title:not([hidden]))>.npe-doc .alignfull.is-layout-constrained:not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"])>.alignfull{
	--np-parent-padding-left:var(--npe-tt5-root-padding-left);
	--np-parent-padding-right:var(--npe-tt5-root-padding-right);
}
/* 显示模板时由模板区块承接根留白，正文画布跟随插槽的实际内边距。 */
body.npe-template-context>.npe-doc>:is(.np-template-main,.alignfull):has(.npe-template-context__content){
	width:calc(100% + var(--npe-tt5-root-padding-left) + var(--npe-tt5-root-padding-right));
	margin-left:calc(-1 * var(--npe-tt5-root-padding-left))!important;
	margin-right:calc(-1 * var(--npe-tt5-root-padding-right))!important;
}
body.npe-template-context :is(
	:is(.np-template-main,main,.alignfull).is-layout-constrained:has(.npe-template-context__content),
	.npe-template-context__content.is-layout-constrained:is(.alignfull,.is-layout-flow > *),
	.npe-template-context__content .npe-doc .alignfull.is-layout-constrained
):not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"]){
	padding-left:var(--npe-tt5-root-padding-left);
	padding-right:var(--npe-tt5-root-padding-right);
}
body.npe-template-context :is(
	:is(.np-template-main,main,.alignfull).is-layout-constrained:has(.npe-template-context__content),
	.npe-template-context__content .npe-doc .alignfull.is-layout-constrained
):not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"])>.alignfull,
body.npe-template-context .npe-template-context__content.is-layout-constrained:is(.alignfull,.is-layout-flow > *):not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"])>.npe-canvas{
	--np-parent-padding-left:var(--npe-tt5-root-padding-left);
	--np-parent-padding-right:var(--npe-tt5-root-padding-right);
}
body.npe-template-context .npe-template-context__content.is-layout-constrained>.npe-canvas>.npe-doc>.alignfull{
	width:calc(100% + var(--np-parent-padding-left,0px) + var(--np-parent-padding-right,0px));
	margin-left:calc(-1 * var(--np-parent-padding-left,0px))!important;
	margin-right:calc(-1 * var(--np-parent-padding-right,0px))!important;
}
body.npe-template-context [data-npe-template-feature]:where(:not(:first-child,[class*="has-margin-top-"],[style*="margin-top:"],[style*="margin-block"])){
	margin-block-start:var(--np-parent-block-gap,var(--np-style-block-gap,1.2rem));
}
/* 部件使用预览内容的布局，只有模板顶层的引用需要跨过画布留白。 */
body.npe-template-context .npe-plugin[data-block="core/template-part"]:where(:not(.npe-template-context__content *)):has(>.npe-plugin__body>.npe-preview>.np-template-part){
	padding:0;
	border:0;
	border-radius:0;
	white-space:normal;
}
body.npe-template-context>.npe-doc>.npe-plugin[data-block="core/template-part"]:has(>.npe-plugin__body>.npe-preview>.np-template-part){
	width:calc(100% + var(--npe-tt5-root-padding-left) + var(--npe-tt5-root-padding-right));
	max-width:none;
	margin-left:calc(-1 * var(--npe-tt5-root-padding-left))!important;
	margin-right:calc(-1 * var(--npe-tt5-root-padding-right))!important;
}
body.npe-template-context .np-template-part:where(:not(.npe-template-context__content *))>.np-region>p:where(:not([class*="has-margin-top-"],[style*="margin-top:"],[style*="margin-block"],[style*="margin:"])){
	margin-block-start:1em;
}
body.npe-template-context .np-template-part:where(:not(.npe-template-context__content *))>.np-region>p:where(:not([class*="has-margin-bottom-"],[style*="margin-bottom:"],[style*="margin-block"],[style*="margin:"])){
	margin-block-end:1em;
}
body.npe-template-context :is(.site-header,.site-footer)>.np-region>.np-group.is-layout-constrained:where(:not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"])),
body.npe-template-context :is(.site-header,.site-footer)>.np-region>.np-group.is-layout-flow>.np-group.is-layout-constrained:where(:not(.np-has-inline-padding,[style*="padding-left:"],[style*="padding-right:"],[style*="padding-inline"],[style*="padding:"])){
	padding-left:var(--npe-tt5-root-padding-left);
	padding-right:var(--npe-tt5-root-padding-right);
}
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("sourceDir", type=Path)
    parser.add_argument("outputThemeDir", type=Path)
    args = parser.parse_args()
    source, output = args.sourceDir.resolve(), args.outputThemeDir.resolve()
    if source == output or source in output.parents or output in source.parents:
        parser.error("上游目录与输出目录必须彼此独立")
    base = read_json(source / "theme.json")
    grouped = {name: [] for name in SOURCE_GROUPS}
    for path in sorted((source / "styles").rglob("*.json")):
        relative = path.relative_to(source / "styles")
        category = relative.parts[0] if len(relative.parts) > 1 else "global"
        grouped[category].append((path, read_json(path)))
    counts = {name: len(items) for name, items in grouped.items()}
    if counts != SOURCE_GROUPS:
        raise ValueError(f"上游样式清单变化，需重新审核：{counts}")
    block_styles = [dict(document, source=path.relative_to(source).as_posix()) for category in ("sections", "blocks") for path, document in grouped[category]]
    write_json(output / "theme.json", manifest(base, block_styles))
    documents = [base]
    mapping = ["Twenty Twenty-Five 1.5 source → NetPress output", ""]
    for category in ("global", "colors", "typography"):
        for path, document in grouped[category]:
            combined = merge(base, document)
            target = output / "styles" / f"{category}-{path.stem}.json"
            write_json(target, {
                "title": {"global": "整体", "colors": "配色", "typography": "字体"}[category] + " · " + document["title"],
                "settings": settings_native(combined["settings"]),
                "styles": compile_styles(combined, block_styles),
            })
            mapping.append(path.relative_to(source).as_posix() + " -> " + target.relative_to(output).as_posix())
            documents.append(document)
    for item in block_styles:
        mapping.append(item["source"] + " -> theme.json blockStyles; every styles.css .is-style-" + item["slug"])
    write(output / "styles/source-map.txt", "\n".join(mapping) + "\n")
    fonts = font_faces(documents, source)
    upstream_css = custom_css((source / "style.css").read_text(encoding="utf-8-sig").replace(":where(.wp-site-blocks *:focus)", "body :where(*:focus)"))
    editor_upstream = custom_css((source / "assets/css/editor-style.css").read_text(encoding="utf-8-sig"))
    # WordPress 用 320–1340px 视口缩放这些原版自定义字号。
    fluid_titles = (
        ".np-site-title.is-tt5-large-site-title,.is-tt5-large-site-title>.np-site-title"
        "{font-size:clamp(50.171px,3.136rem + ((var(--npe-preview-viewport-unit,1vw) - 3.2px) * 4.885),100px)}\n"
        ".is-tt5-fluid-product-title"
        "{font-size:clamp(4.371rem,4.371rem + ((var(--npe-preview-viewport-unit,1vw) - 0.2rem) * 8.202),9.6rem)}\n"
        ".is-tt5-fluid-bio-title"
        "{font-size:clamp(8.042rem,8.042rem + ((var(--npe-preview-viewport-unit,1vw) - 0.2rem) * 21.895),22rem)}\n"
    )
    shared = fonts + BASE_CSS + upstream_css + fluid_titles
    write(output / "assets/main.css", "/* Generated from Twenty Twenty-Five 1.5; GPL-2.0-or-later. */\n" + shared + FRONT_CSS)
    # 由 EditorStylesPipeline/CssScope 统一重写选择器；不要手动再加 .npe-canvas。
    editor_tokens = EDITOR_LAYOUT_CSS + (
        ".npe-doc{--np-post-template-gap:var(--np-style-block-gap,1.2rem)}\n"
        ".npe-doc .np-block-table>figcaption{color:inherit}\n"
    )
    inline_code = (
        ".npe-doc code:where(:not(.np-block-code code))"
        "{margin:0;padding:0;background:none;font-family:monospace;font-size:inherit}\n"
    )
    write(output / "assets/editor.css", "/* EditorStylesPipeline scopes every rule to .npe-canvas. */\n" + shared + editor_upstream + editor_tokens + inline_code + SEARCH_CSS)
    print("Converted 32 sources: 23 selectable variations, 5 section styles, 4 block styles.")
    print(f"Embedded {fonts.count('@font-face')} unique font faces; every source font path exists.")


if __name__ == "__main__":
    main()
