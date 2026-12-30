using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What the commands and the hub say to each other.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(AffectedResult))]
[JsonSerializable(typeof(ItemList))]
[JsonSerializable(typeof(MarkRequest))]
[JsonSerializable(typeof(MarkResult))]
[JsonSerializable(typeof(UploadProgress))]
[JsonSerializable(typeof(UploadReceipt))]
internal sealed partial class VardhallJsonContext : JsonSerializerContext;
