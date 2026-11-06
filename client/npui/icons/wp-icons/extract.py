"""从 WordPress 打包脚本里提取 @wordpress/icons 的图标（GPL-2.0-or-later，见同目录 README.md）。

用法（在本目录）：
    python -I extract.py ../../../../artifacts/wp-source/wp-includes/js/dist
读该目录下的 *.js（不含 .min.js），找 `// packages/icons/build-module/library/<名字>.mjs` 段，
把其中的 SVG（viewBox）与子元素（Path / Circle / Rect / G 里的这些）解析成 JSON，写到 wp-icons.json。
只保留下面 KEEP 列出的名字（编辑器用得到的），免得把整套几百个图标都搬进来。
"""
import json
import os
import re
import sys

KEEP = {
    "post-comments", "comment-author-name", "comment-content", "comment-edit-link", "comment-reply-link",
    "square", "fullscreen", "site-logo", "crop", "pages", "time", "word-count", "post-comments-count", "post-comments-form", "next", "previous", "title", "login", "comment-author-avatar",
    # 头部与外壳
    "plus", "close", "close-small", "undo", "redo", "list-view", "chevron-left", "chevron-right", "chevron-up", "chevron-down",
    "chevron-left-small", "chevron-right-small", "drawer-left", "drawer-right", "desktop", "tablet", "mobile", "more-vertical",
    "check", "external", "search", "cog", "styles", "help", "keyboard", "copy", "trash", "lock", "lock-small", "lock-outline", "unlock", "info",
    "arrow-left", "arrow-right", "arrow-up", "arrow-down", "drag-handle", "funnel", "seen", "unseen", "pencil", "edit",
    "post", "page", "post-featured-image", "post-title", "post-content", "post-date", "post-excerpt", "post-author", "post-list", "loop", "layout",
    "symbol", "symbol-filled", "pin", "home", "file", "media", "audio", "video", "upload", "settings", "plugins", "reset", "rotate-left",
    # 区块
    "query-pagination", "query-pagination-previous", "query-pagination-numbers", "query-pagination-next",
    "paragraph", "heading", "heading-level-1", "heading-level-2", "heading-level-3", "heading-level-4", "heading-level-5", "heading-level-6", "math",
    "list", "list-item", "quote", "code", "preformatted", "image", "gallery", "embed-generic", "separator", "buttons", "button",
    "columns", "column", "group", "row", "stack", "grid", "table", "html", "classic", "block-default", "block-table", "shortcode",
    "spacer", "resize-corner-ne", "cover", "media-and-text", "pull-left", "pull-right", "format-list-bullets", "format-list-numbered", "format-indent",
    "format-outdent", "page-break", "verse", "details", "header", "footer", "sidebar", "widget",
    # 格式与对齐
    "format-bold", "format-italic", "link", "link-off", "format-strikethrough", "format-underline", "superscript", "subscript",
    "code-inline", "keyboard-return", "align-left", "align-center", "align-right", "align-justify", "align-none", "position-left",
    "position-center", "position-right", "stretch-wide", "stretch-full-width", "justify-left", "justify-center", "justify-right",
    "justify-space-between", "text-color", "color", "typography", "border", "shadow", "aspect-ratio", "text-horizontal", "text-vertical",
    # 其他
    "category", "tag", "comment", "people", "archive", "calendar", "scheduled", "published", "pending", "drafts", "not-allowed", "backup",
    "icon", "flip-horizontal", "flip-vertical", "rotate-right", "breadcrumbs", "rss", "playlist", "playlist-track", "share",
    "wordpress", "globe", "envelope", "cloud-upload", "download", "shuffle", "replace", "caution", "error", "warning",
}


def parse_attrs(text):
    attrs = {}
    for m in re.finditer(r'(\w+):\s*"([^"]*)"', text):
        attrs[m.group(1)] = m.group(2)
    for m in re.finditer(r'(\w+):\s*([0-9.]+)(?=[,\s}])', text):
        attrs.setdefault(m.group(1), m.group(2))
    return attrs


def parse_block(block):
    svg = re.search(r'import_primitives\d*\.SVG,\s*\{([^}]*?)children:', block, re.S)
    if not svg:
        return None
    view_box = re.search(r'viewBox:\s*"([^"]+)"', svg.group(1))
    children = []
    for m in re.finditer(r'import_primitives\d*\.(Path|Circle|Rect)\s*,\s*\{([^{}]*)\}', block):
        attrs = parse_attrs(m.group(2))
        attrs.pop("children", None)
        children.append({"tag": m.group(1).lower(), "attrs": attrs})
    if not children:
        return None
    return {"viewBox": view_box.group(1) if view_box else "0 0 24 24", "children": children}


def main(directory):
    icons = {}
    marker = re.compile(r'// packages/icons/build-module/library/([\w-]+)\.mjs\n')
    for name in sorted(os.listdir(directory)):
        if not name.endswith(".js") or name.endswith(".min.js"):
            continue
        source = open(os.path.join(directory, name), encoding="utf-8").read()
        starts = [(m.group(1), m.end()) for m in marker.finditer(source)]
        for index, (icon, start) in enumerate(starts):
            if icon not in KEEP or icon in icons:
                continue
            end = source.find("// packages/", start)
            parsed = parse_block(source[start:end if end > 0 else start + 4000])
            if parsed:
                icons[icon] = parsed
        # 内容图标区块的插入器标记来自 block-library 自己的 24px 图形。
        if "icon" not in icons and (start := source.find("// packages/block-library/build-module/icon/icon.mjs\n")) >= 0:
            start = source.find("\n", start) + 1
            end = source.find("// packages/", start)
            block = re.sub(r'import_components\d*\.(SVG|Path|Circle|Rect)', r'import_primitives.\1', source[start:end])
            if parsed := parse_block(block):
                icons["icon"] = parsed
    here = os.path.dirname(os.path.abspath(__file__))
    with open(os.path.join(here, "wp-icons.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(dict(sorted(icons.items())), f, ensure_ascii=False, indent=1)
        f.write("\n")
    missing = sorted(KEEP - icons.keys())
    print(f"wp-icons.json：{len(icons)} 个；没找到 {len(missing)} 个：{', '.join(missing)}")


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "../../../../artifacts/wp-source/wp-includes/js/dist")
