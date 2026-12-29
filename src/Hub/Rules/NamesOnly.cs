using System.Text.Json.Serialization;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Refuses a number, because a later version can give it to another name.</summary>
internal sealed class NamesOnly<T>() : JsonStringEnumConverter<T>(namingPolicy: null, allowIntegerValues: false)
    where T : struct, Enum;
