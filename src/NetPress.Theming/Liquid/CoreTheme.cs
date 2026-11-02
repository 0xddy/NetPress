namespace NetPress.Theming.Liquid;

/// <summary>核心默认（分层合并的最底层）：基础设计令牌与区块默认样式。主题没定义的槽位从这里来，所以任何主题都有完整的 <c>--np-*</c> 集合。</summary>
public static class CoreTheme
{
    /// <summary>
    /// 默认的 <c>settings</c>。<c>spacing.spacingSizes</c> 是带 slug 的间距刻度（<c>spacing.scale</c> 是旧的按序号出令牌的那组，两者并存）：
    /// 编辑器的间距控件按它出选项，supports 包装输出 <c>has-padding-{slug}</c> / <c>has-margin-top-{slug}</c> / <c>has-margin-bottom-{slug}</c>，
    /// 规则由 <see cref="StyleCss.Presets"/> 生成。slug 用 <c>10…60</c> 的数字刻度（与 WordPress 的 <c>spacingSizes</c> 一致），
    /// 主题可以整组替换或按 slug 覆盖单个。
    /// </summary>
    public const string SettingsJson = """
        {
          "color": {
            "defaultGradients": false,
            "palette": [
              { "slug": "primary", "name": "主色", "value": "#2f5fd0" },
              { "slug": "surface", "name": "底色", "value": "#ffffff" },
              { "slug": "text", "name": "文字", "value": "#1f2328" },
              { "slug": "muted", "name": "次要文字", "value": "#57606a" },
              { "slug": "border", "name": "边框", "value": "#d0d7de" }
            ],
            "custom": true
          },
          "typography": {
            "fontFamilies": [
              { "slug": "body", "name": "正文", "value": "system-ui, -apple-system, \"Segoe UI\", \"PingFang SC\", \"Microsoft YaHei\", sans-serif" },
              { "slug": "mono", "name": "等宽", "value": "ui-monospace, SFMono-Regular, Menlo, Consolas, monospace" }
            ],
            "fontSizes": [
              { "slug": "sm", "name": "小", "value": "0.875rem" },
              { "slug": "md", "name": "正文", "value": "1rem" },
              { "slug": "lg", "name": "大", "value": "1.25rem" },
              { "slug": "xl", "name": "标题", "value": "1.75rem" }
            ]
          },
          "layout": { "contentSize": "720px", "wideSize": "1200px" },
          "spacing": {
            "scale": [ "0.25rem", "0.5rem", "1rem", "2rem", "4rem" ],
            "spacingSizes": [
              { "slug": "10", "name": "最小", "value": "0.5rem" },
              { "slug": "20", "name": "小", "value": "0.75rem" },
              { "slug": "30", "name": "中", "value": "1rem" },
              { "slug": "40", "name": "大", "value": "1.5rem" },
              { "slug": "50", "name": "很大", "value": "2rem" },
              { "slug": "60", "name": "最大", "value": "3rem" }
            ]
          }
        }
        """;

    /// <summary>默认的 <c>styles</c>（全局、元素、区块三级）。</summary>
    public const string StylesJson = """
        {
          "color": { "background": "surface", "text": "text" },
          "typography": { "fontFamily": "body", "fontSize": "md", "lineHeight": "1.6" },
          "elements": {
            "link": { "color": "primary" },
            "heading": { "lineHeight": "1.25" }
          },
          "blocks": {
            "core/quote": { "borderLeft": "4px solid border", "padding": "0 1rem", "color": "muted" },
            "core/code": { "fontFamily": "mono", "fontSize": "sm" },
            "core/separator": { "border": "0", "borderTop": "1px solid border" }
          }
        }
        """;
}
