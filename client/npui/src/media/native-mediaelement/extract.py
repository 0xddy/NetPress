"""从只读参考缓存生成经典媒体预览资源，只清理行尾空白。"""
from pathlib import Path
import hashlib
import sys

source = Path(sys.argv[1])
target = Path(__file__).resolve().parent
for name, inputs in {
    "player.js": ["mediaelement-and-player.js"],
    "player.css": ["mediaelementplayer-legacy.css", "wp-mediaelement.css"],
    "mejs-controls.svg": ["mejs-controls.svg"],
}.items():
    content = "\n".join((source / name).read_text(encoding="utf-8") for name in inputs)
    content = "\n".join(line.rstrip(" \t") for line in content.splitlines()).rstrip() + "\n"
    (target / name).write_text(content, encoding="utf-8")
    print(name, hashlib.sha256((target / name).read_bytes()).hexdigest())
