using System.Text.Json.Serialization;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Refuses everything that it does not know, because a condition that is left out makes a rule match more.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    Converters = [typeof(NamesOnly<RuleEffect>), typeof(NamesOnly<Severity>), typeof(NamesOnly<BuildKind>), typeof(NamesOnly<CheckMode>)])]
[JsonSerializable(typeof(RuleScope))]
[JsonSerializable(typeof(OwnRuleRequest))]
[JsonSerializable(typeof(RuleFile))]
internal sealed partial class RuleJsonContext : JsonSerializerContext;
