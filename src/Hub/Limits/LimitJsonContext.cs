using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>Refuses everything that it does not know, because a change that is only understood in part does something else.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(LimitRequest))]
internal sealed partial class LimitJsonContext : JsonSerializerContext;
