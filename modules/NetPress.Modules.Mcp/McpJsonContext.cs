using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetPress.Modules.Mcp;

/// <summary>MCP 工具参数与输出的源生成 JSON 序列化上下文。</summary>
[JsonSerializable(typeof(IDictionary<string, JsonElement>), TypeInfoPropertyName = "ToolArguments")]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class McpJsonContext : JsonSerializerContext;
