using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Notaro.Json;

[JsonSerializable(typeof(JsonNode))]
internal sealed partial class NodeContext : JsonSerializerContext;