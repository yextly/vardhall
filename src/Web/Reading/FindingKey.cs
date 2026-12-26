using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Web.Reading;

/// <summary>One vulnerability in one version of a component, whatever build contains it and whatever source reports it.</summary>
internal readonly record struct FindingKey(string Vulnerability, string Component)
{
    public static FindingKey Create(Finding finding) => new(finding.Vulnerability.Id, finding.Component.Key);
}
