namespace NetPress.Api;

/// <summary>REST 基础设施的宿主级选项（配置节 <c>Api</c>）。</summary>
public sealed class ApiOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Api";

    /// <summary>是否出 OpenAPI 文档与 Scalar 交互页。</summary>
    public bool Docs { get; set; } = true;

    /// <summary>OpenAPI 文档地址。</summary>
    public string OpenApiPath { get; set; } = "/api/openapi/v1.json";

    /// <summary>交互式文档地址。</summary>
    public string DocsPath { get; set; } = "/api/docs";

    /// <summary>防伪头名（cookie 登录的 API 写请求必须带）。</summary>
    public string CsrfHeaderName { get; set; } = "X-CSRF-Token";

    /// <summary>防伪 cookie 名。</summary>
    public string CsrfCookieName { get; set; } = "np_csrf";

    /// <summary>列表的每页上限。</summary>
    public int MaxPageSize { get; set; } = 100;
}
