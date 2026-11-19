namespace NetPress.Rendering;

/// <summary>为已授权的后台模板预览请求指定一个页面模板。</summary>
public interface ITemplatePreviewFeature
{
    /// <summary>当前主题目录中已校验的模板文件路径。</summary>
    string TemplatePath { get; }

    /// <summary>是否为无内容上下文的模板画布提供动态区块示例。</summary>
    bool UseExamples => false;
}
