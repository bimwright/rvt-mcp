using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests.Shared.Infrastructure
{
    public class DryRunRequestTests
    {
        [Theory]
        [InlineData("{\"dryRun\":true}", true)]
        [InlineData("{\"dry_run\":true}", true)]
        [InlineData("{\"dry_run\":\"true\"}", true)]
        [InlineData("{\"dryRun\":false}", false)]
        [InlineData("{\"dry_run\":null}", false)]
        [InlineData("{\"elementIds\":[1]}", false)]
        [InlineData("[]", false)]
        public void A_dry_run_is_recognized_by_either_key(string parameters, bool expected)
            => Assert.Equal(expected, DryRunRequest.IsRequested(JToken.Parse(parameters)));

        [Fact]
        public void No_parameters_is_not_a_dry_run() => Assert.False(DryRunRequest.IsRequested(null));
    }
}
