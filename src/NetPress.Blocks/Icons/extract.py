"""只读解析 WordPress 图标清单和 SVG，重建同目录的 core-icons.json；不执行 PHP。"""
import json
from pathlib import Path
import re
import sys


def extract(manifest_path, svg_directory):
    source = Path(manifest_path).read_text(encoding="utf-8")
    entries = re.findall(
        r"'([\w-]+)'\s*=>\s*array\(\s*'label'\s*=>\s*_x\(\s*'((?:\\.|[^'])*)',\s*'icon label'\s*\),\s*'filePath'\s*=>\s*'([^']+)'",
        source,
    )
    if not entries:
        raise ValueError("没有找到原生图标清单条目")
    directory = Path(svg_directory).resolve()
    result = []
    for name, _label, filename in entries:
        if not re.fullmatch(r"[a-z0-9](?:[a-z0-9_-]*[a-z0-9])?", name):
            raise ValueError("图标标识不合法：" + name)
        path = (directory / filename).resolve()
        if not path.is_relative_to(directory) or path.suffix.lower() != ".svg":
            raise ValueError("SVG 路径越过输入目录或扩展名不合法")
        key = "IconLibrary." + "".join(part[0].upper() + part[1:] for part in name.split("-"))
        result.append({"name": "core/" + name, "label": key, "content": path.read_text(encoding="utf-8").strip()})
    if len({item["name"] for item in result}) != len(result):
        raise ValueError("原生清单包含重复图标")
    target = Path(__file__).with_name("core-icons.json")
    target.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print("core-icons.json: " + str(len(result)) + " native content icons")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("用法：python -I extract.py <icon-library-manifest.php> <SVG目录>")
    extract(sys.argv[1], sys.argv[2])
