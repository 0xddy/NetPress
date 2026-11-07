using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Theming;

/// <summary>评论表单共用一次带 CSP nonce 的前台回复脚本。</summary>
internal sealed class CommentReplyAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(CommentReplyAssets).Assembly.GetManifestResourceStream("NetPress.Theming.CommentReply.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
    private int _enqueued;
    private int _moderationEnqueued;

    public void Enqueue()
    {
        if (services.GetService<IAssetQueue>() is { } queue && Interlocked.Exchange(ref _enqueued, 1) == 0)
            queue.AddInlineScript(Script.Value);
    }

    public void EnqueueModerationStyle()
    {
        if (services.GetService<IAssetQueue>() is { } queue && Interlocked.Exchange(ref _moderationEnqueued, 1) == 0)
            queue.AddInlineStyle("body:has(.comment-awaiting-moderation:not(.np-comment-form-moderation)) .np-comment-form-moderation{display:none}");
    }
}
