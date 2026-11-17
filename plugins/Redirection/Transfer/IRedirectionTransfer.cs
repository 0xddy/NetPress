namespace NetPress.Plugins.Redirection.Transfer;

/// <summary>无数据库和网络副作用的文件转换契约。</summary>
public interface IRedirectionTransfer
{
    /// <summary>解析 JSON、CSV、Apache 或 _redirects。格式错误抛 RedirectionException；不支持的独立行列入 Warnings。</summary>
    TransferBundle Parse(ImportRequest request);

    /// <summary>导出所选分区；格式为 json、csv、apache、nginx、redirects。不得导出密钥。</summary>
    ExportFile Write(TransferBundle bundle, ExportRequest request, DateTimeOffset now);
}
