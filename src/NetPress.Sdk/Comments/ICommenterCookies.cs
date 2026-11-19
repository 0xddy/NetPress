namespace NetPress.Comments;

/// <summary>评论者明确同意在浏览器中记住的公开联系资料；不能作为登录或审核依据。</summary>
public sealed class CommenterDetails
{
    /// <summary>评论时使用的名字。</summary>
    public string Name { get; set; } = "";

    /// <summary>评论邮箱，仅回填当前浏览器的表单，不输出给其他访客。</summary>
    public string Email { get; set; } = "";

    /// <summary>个人网站。</summary>
    public string Url { get; set; } = "";
}

/// <summary>当前请求的评论者浏览器偏好；服务端保护内容并限制有效期，不设置任何认证身份。</summary>
public interface ICommenterCookies
{
    /// <summary>读取有效的已记住资料；没有、损坏或过期时为空。</summary>
    /// <returns>仅供表单回填的资料。</returns>
    CommenterDetails? Read();

    /// <summary>评论成功后根据用户选择记住资料；空值表示撤回同意并清除现有记录。</summary>
    /// <param name="details">已通过提交规则的资料；空值清除。</param>
    void Write(CommenterDetails? details);
}
