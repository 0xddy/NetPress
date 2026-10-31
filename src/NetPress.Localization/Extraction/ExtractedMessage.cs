namespace NetPress.Localization.Extraction;

/// <summary>源码里提取到的一处原文。</summary>
/// <param name="Context">上下文（<c>msgctxt</c>）；没有上下文为 <see langword="null"/>。</param>
/// <param name="Id">原文（<c>msgid</c>）。</param>
/// <param name="PluralId">复数原文（<c>msgid_plural</c>）；不是单复数调用为 <see langword="null"/>。</param>
/// <param name="File">相对根目录、正斜杠的路径。</param>
/// <param name="Line">原文字面量所在行（从 1 数）。</param>
/// <param name="Comment">给译者的说明（前一行的 translators: 注释）；没有为 <see langword="null"/>。</param>
public sealed record ExtractedMessage(string? Context, string Id, string? PluralId, string File, int Line, string? Comment);
