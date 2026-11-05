"""从只读 WordPress 参考缓存提取共享播放器；不运行原生脚本或访问网络。"""
import hashlib
import pathlib
import sys

source = pathlib.Path(sys.argv[1]).read_text(encoding="utf-8")
start = source.index("// node_modules/colord/index.mjs")
end = source.index("// packages/block-library/build-module/playlist/view.mjs", start)
player = source[start:end].replace('at() && (window.WaveformPlayer = A);\n', '')
player = "\n".join(line.rstrip(" \t") for line in player.splitlines()) + "\n"
assert 'function initWaveformPlayer(' in player and 'from "@wordpress/interactivity"' not in player
header = "/*! WordPress 7.1.4 waveform player snapshot; see THIRD-PARTY-NOTICES.txt. */\n"
root = pathlib.Path(__file__).resolve().parent
(root / "player.js").write_text(header + player.rstrip() + "\nexport { initWaveformPlayer };\n", encoding="utf-8")
css = "\n".join(pathlib.Path(p).read_text(encoding="utf-8") for p in sys.argv[2:])
(root / "player.css").write_text(header + css.rstrip() + "\n", encoding="utf-8")
print(hashlib.sha256((root / "player.js").read_bytes()).hexdigest())
print(hashlib.sha256((root / "player.css").read_bytes()).hexdigest())
