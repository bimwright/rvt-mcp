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

        [Theory]
        [InlineData("{\"dry_run\":true}", true)]
        [InlineData("{\"dryRun\":true}", true)]
        [InlineData("{\"dry_run\":false}", false)]
        [InlineData("{\"updated\":true}", false)]
        [InlineData("{\"results\":[{\"ok\":true,\"data\":{\"dry_run\":true}},{\"ok\":true,\"data\":{\"dryRun\":true}}],\"rolledBack\":false}", true)]
        [InlineData("{\"results\":[{\"ok\":true,\"data\":{\"dry_run\":true}},{\"ok\":true,\"data\":{\"elementId\":1}}],\"rolledBack\":false}", false)]
        [InlineData("{\"results\":[{\"ok\":true}],\"rolledBack\":false}", false)]
        [InlineData("{\"results\":[],\"rolledBack\":false}", false)]
        [InlineData("{\"dry_run\":true,\"results\":[{\"element_id\":1,\"status\":\"planned\"}]}", true)]
        public void A_dry_run_result_is_recognized_also_when_a_batch_holds_nothing_else(string data, bool expected)
            => Assert.Equal(expected, DryRunRequest.IsResult(JToken.Parse(data)));
    }
}
