using RvtMcp.Server.Memory;
using Xunit;

namespace RvtMcp.Tests;

public class PatternDetectorTests
{
    [Theory]
    [MemberData(nameof(Cultures.All), MemberType = typeof(Cultures))]
    public void Error_rate_text_is_the_same_in_every_culture(string culture)
    {
        var detector = new PatternDetector();
        detector.Record("create_wall", true);
        detector.Record("create_wall", false);
        detector.Record("create_wall", false);

        var report = Cultures.Run(culture, detector.GetReport);

        Assert.Contains("High error rate: create_wall (2/3 = 67%)", report.Flags);
    }
}
