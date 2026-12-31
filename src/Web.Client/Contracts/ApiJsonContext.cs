using System.Text.Json.Serialization;

namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>Used by both sides, so they cannot disagree.</summary>
[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Answer<Overview>))]
[JsonSerializable(typeof(Answer<FindingList>))]
[JsonSerializable(typeof(Answer<FindingDetail>))]
[JsonSerializable(typeof(Answer<SearchResult>))]
[JsonSerializable(typeof(Answer<ProductList>))]
[JsonSerializable(typeof(Answer<IReadOnlyList<VmSummary>>))]
[JsonSerializable(typeof(Answer<BuildDetail>))]
[JsonSerializable(typeof(Answer<IReadOnlyList<EnvironmentSummary>>))]
[JsonSerializable(typeof(Answer<EnvironmentDetail>))]
[JsonSerializable(typeof(Answer<SupportList>))]
[JsonSerializable(typeof(Answer<SupportDetail>))]
[JsonSerializable(typeof(Answer<RetirementList>))]
[JsonSerializable(typeof(Answer<IReadOnlyList<PlatformLink>>))]
[JsonSerializable(typeof(Answer<IReadOnlyList<PluginStatus>>))]
[JsonSerializable(typeof(Answer<IReadOnlyList<FalseAlarmCheckStatus>>))]
[JsonSerializable(typeof(Failure))]
[JsonSerializable(typeof(IReadOnlyList<SignInChoice>))]
[JsonSerializable(typeof(PasswordSignIn))]
[JsonSerializable(typeof(SignInAnswer))]
[JsonSerializable(typeof(LinkUse))]
[JsonSerializable(typeof(SetUpInfo))]
[JsonSerializable(typeof(SetUpRequest))]
[JsonSerializable(typeof(SessionInfo))]
[JsonSerializable(typeof(IReadOnlyList<AccountInfo>))]
[JsonSerializable(typeof(AccountRequest))]
[JsonSerializable(typeof(AccountChange))]
[JsonSerializable(typeof(PersonalLinkInfo))]
[JsonSerializable(typeof(IReadOnlyList<KeyInfo>))]
[JsonSerializable(typeof(KeyRequest))]
[JsonSerializable(typeof(KeyCreated))]
[JsonSerializable(typeof(AuditPage))]
[JsonSerializable(typeof(DecisionRequest))]
[JsonSerializable(typeof(SeveralDecisionsRequest))]
[JsonSerializable(typeof(Answer<IReadOnlyList<ExceptionInfo>>))]
[JsonSerializable(typeof(ExceptionRequest))]
[JsonSerializable(typeof(ExceptionReview))]
[JsonSerializable(typeof(Answer<IReadOnlyList<RuleStatus>>))]
[JsonSerializable(typeof(RuleChange))]
[JsonSerializable(typeof(OwnRuleChange))]
[JsonSerializable(typeof(RuleImport))]
[JsonSerializable(typeof(Answer<IReadOnlyList<OwnRuleInfo>>))]
[JsonSerializable(typeof(OwnRuleRequest))]
[JsonSerializable(typeof(RuleScope))]
[JsonSerializable(typeof(RuleCounts))]
[JsonSerializable(typeof(Answer<LimitList>))]
[JsonSerializable(typeof(LimitChange))]
[JsonSerializable(typeof(Answer<ExpiryInfo>))]
[JsonSerializable(typeof(ExpiryChange))]
public sealed partial class ApiJsonContext : JsonSerializerContext;

/// <param name="Reason">Written for the reader of the page. It has no address and no key.</param>
/// <param name="Details">The causes, only for administrators. They name plugins and their sources. Null when there is nothing to add.</param>
public sealed record Failure(string Reason, IReadOnlyList<string>? Details = null) : IExplained
{
    public object WithoutCauses() => this with { Details = null };
}
