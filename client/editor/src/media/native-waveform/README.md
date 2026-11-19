# 原生播放列表的共享波形播放器

从只读参考版本 WordPress 7.1.4 的 playlist/view.js 中提取 colord、ArrayPress Waveform Player 及 WordPress 波形适配函数。保留原生播放器、Web Audio 解码、六种波形、键盘播放与定位、封面和可访问标签；移除 WordPress Interactivity 状态层及 `window.WaveformPlayer` 全局赋值，只清理行尾空白。编辑器按 ESM 导入，服务端嵌入同一文件后仅将末尾 export 换成私有适配器入口，避免维护两份播放器。

上游：<https://github.com/arraypress/waveform-player>、<https://github.com/omgovich/colord>；两项 MIT 许可及 WordPress GPL-2.0-or-later 归属随 THIRD-PARTY-NOTICES.txt 分发。播放器本体及原生适配函数来自固定参考缓存，不自动升级到上游新版本。真实音频解码失败时沿用原生占位波形，不把占位图当作音频分析结果。

在仓库根只读重新生成：

```powershell
python -I client/editor/src/media/native-waveform/extract.py artifacts/wp-source/wp-includes/js/dist/script-modules/block-library/playlist/view.js artifacts/editor-next-query-source/wp-final-entries/playlist/style.css artifacts/editor-next-query-source/wp-final-entries/playlist-track/style.css artifacts/editor-next-query-source/wp-final-entries/audio/style.css
```
