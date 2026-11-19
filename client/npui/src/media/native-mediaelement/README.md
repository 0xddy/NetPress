# 经典媒体预览

固定使用参考 WordPress 7.1.4 自带的 MediaElement 4.2.17、legacy 样式、WordPress 样式覆盖与控件 SVG。保留上游 MIT 标记；WordPress 样式归属 GPL-2.0-or-later，完整许可见 THIRD-PARTY-NOTICES.txt。入口通过独立构造器使用，网站不需要 jQuery 或 WordPress 全局对象。

NetPress 只启用 html5 renderer，保留音视频原生控件作为加载失败回退；不启用 Flash、第三方嵌入或远端播放器加载。组件按需加载，关闭/切换/删除附件及增强导航移除节点时销毁并停止音视频。

上游 JS/CSS 保留原格式，不套用本站的语义色板 lint；仅精确排除这两个固定文件，资源完整性按只读源缓存和提取规则核对。

从只读缓存重新生成（不执行 WordPress）：

```powershell
python -I client/npui/src/media/native-mediaelement/extract.py artifacts/editor-next-query-source/media-preview-research
```
