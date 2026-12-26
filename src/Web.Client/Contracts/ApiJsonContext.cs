using System.Text.Json.Serialization;

namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>Used by both sides, so they cannot disagree.</summary>
[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Answer<Overview>))]
[JsonSerializable(typeof(Answer<FindingList>))]
[JsonSerializable(typeof(Answer<FindingDetail>))]
[JsonSerializable(typeof(Answer<SearchResult>))]
[JsonSerializable(typeof(Answer<ProductList>))]
[JsonSerializable(typeof(Answer<BuildDetail>))]
[JsonSerializable(typeof(Answer<IReadOnlyList<EnvironmentSummary>>))]
[JsonSerializable(typeof(Answer<EnvironmentDetail>))]
[JsonSerializable(typeof(Failure))]
public sealed partial class ApiJsonContext : JsonSerializerContext;

/// <param name="Reason">Written for the reader of the page. It has no address and no key.</param>
public sealed record Failure(string Reason);
