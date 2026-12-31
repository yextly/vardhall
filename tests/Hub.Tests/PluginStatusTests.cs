using System.Text.Json;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

public sealed class PluginStatusTests
{
    /// <summary>The whole answer is compared. Whoever adds a property has to set it here too.</summary>
    [Theory]
    [InlineData("A cause.", true)]
    [InlineData(null, false)]
    public void WithoutItsCauseOnlyWhatEverybodyMaySeeIsLeft(string? reason, bool isReasonHidden)
    {
        var time = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var status = new PluginStatus
        {
            Name = "Invented plugin",
            Contents = [PluginContent.Fixes],
            State = PluginState.Failed,
            Reason = reason,
            Failures = [new PluginFailure { Source = "Invented source", Kind = PluginFailureKind.Proxy }],
            IsAnswerMissing = true,
            IsAnswerRefused = true,
            Id = "invented",
            Container = "Plugin container 1",
            AnsweredAt = time,
        };

        // Without a value of its own, a property could reach everybody unseen
        var empty = new PluginStatus { Name = "", Contents = [], State = default };
        Assert.All(typeof(PluginStatus).GetProperties().Where(x => x.Name is not (nameof(PluginStatus.IsReasonHidden) or nameof(PluginStatus.Reason))), x => Assert.NotEqual(JsonSerializer.Serialize(x.GetValue(empty)), JsonSerializer.Serialize(x.GetValue(status))));

        var expected = new PluginStatus { Name = "Invented plugin", Contents = [PluginContent.Fixes], State = PluginState.Failed, IsReasonHidden = isReasonHidden, AnsweredAt = time };
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(status.WithoutCause()));
    }
}
