"""
从 WordPress 的 Dashicons 精灵图（wp-includes/fonts/dashicons.svg，20 网格、nonzero 填充）里取出后台用到的图标，
按 NP/UI 的图标名写进 dashicons.json。用户 2026-10-25 要求菜单、管理栏、编辑器工具条直接用 WordPress 的图标。

许可：Dashicons 是 GPLv2 或更高版本（见同目录 README.md），与 NetPress 的 Apache-2.0 不同；只放在这个目录里，
生成的 C# / TS 表里也单独成一份（DashiconPaths / DASHICON_PATHS），换回自画图标只要删掉这份表。

用法：先 tools/wp-compare/fetch-wp-source.sh 把参考站的字体拷到 artifacts/wp-source，再
  python -I extract.py ../../../../artifacts/wp-source/wp-includes/fonts/dashicons.svg
然后 node scripts/icons.mjs（npui）与 node scripts/icons.mjs（editor）重新生成。
"""
import json
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).parent

# NP/UI 图标名 → Dashicons 的名字
MAP = {
    # 左侧菜单
    "dashboard": "dashboard",
    "posts": "admin-post",
    "media": "admin-media",
    "pages": "admin-page",
    "comments": "admin-comments",
    "appearance": "admin-appearance",
    "plugins": "admin-plugins",
    "users": "admin-users",
    "account": "admin-users",
    "tools": "admin-tools",
    "settings": "admin-settings",
    "collapse": "admin-collapse",
    "calendar": "calendar-alt",
    "missing": "admin-generic",
    # 管理栏
    "home": "admin-home",
    "refresh": "update",
    "search": "search",
    "plus": "plus",
    "list": "menu",
    # 媒体库视图切换
    "media-list-view": "list-view",
    "media-grid-view": "grid-view",
    # 显示选项、编辑框
    "caret-down": "arrow-down",
    "caret-up": "arrow-up",
    "arrow-up-alt2": "arrow-up-alt2",
    "arrow-down-alt2": "arrow-down-alt2",
    # 「发布」框
    "publish-date": "calendar",
    "post-status": "post-status",
    "visibility": "visibility",
    "backup": "backup",
    # 经典编辑器「形式」框
    "post-format-standard": "admin-post",
    "post-format-aside": "format-aside",
    "post-format-audio": "format-audio",
    "post-format-chat": "format-chat",
    "post-format-gallery": "format-gallery",
    "post-format-image": "format-image",
    "post-format-link": "admin-links",
    "post-format-quote": "format-quote",
    "post-format-status": "format-status",
    "post-format-video": "format-video",
    # 设置 → 常规「站点语言」标签后面
    "translation": "translation",
    # 经典编辑器工具条（TinyMCE 在 WordPress 里用的那些）
    "editor-bold": "editor-bold",
    "editor-italic": "editor-italic",
    "editor-strikethrough": "editor-strikethrough",
    "editor-ul": "editor-ul",
    "editor-ol": "editor-ol",
    "editor-quote": "editor-quote",
    "editor-alignleft": "editor-alignleft",
    "editor-aligncenter": "editor-aligncenter",
    "editor-alignright": "editor-alignright",
    "editor-link": "admin-links",
    "editor-more": "editor-insertmore",
    "editor-kitchensink": "editor-kitchensink",
    "editor-expand": "editor-expand",
    "editor-hr": "minus",
    "editor-paste-text": "editor-paste-text",
    "editor-removeformatting": "editor-removeformatting",
    "editor-outdent": "editor-outdent",
    "editor-indent": "editor-indent",
    "editor-customchar": "editor-customchar",
    "editor-textcolor": "editor-textcolor",
    "editor-break": "editor-break",
    "editor-unlink": "editor-unlink",
    "edit": "edit",
    "editor-undo": "undo",
    "editor-redo": "redo",
    # 登录与安装：显示 / 隐藏密码按钮、「记住我」旁的帮助气泡与它的关闭
    "hidden": "hidden",
    "editor-help": "editor-help",
    "no-alt": "no-alt",
}


def main(sprite: str) -> None:
    text = pathlib.Path(sprite).read_text(encoding="utf-8")
    symbols = {m.group(1): m.group(2) for m in re.finditer(r'<symbol viewBox="0 0 20 20" id="([^"]+)">(.*?)</symbol>', text, re.S)}
    out = {}
    for name, wp in sorted(MAP.items()):
        body = symbols[wp]
        paths = re.findall(r'<path[^>]*\sd="([^"]+)"', body)
        if not paths:
            raise SystemExit(f"{wp} 里没有 path")
        out[name] = "".join(paths)
    (HERE / "dashicons.json").write_text(json.dumps(out, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"dashicons: {len(out)}")


if __name__ == "__main__":
    main(sys.argv[1])
