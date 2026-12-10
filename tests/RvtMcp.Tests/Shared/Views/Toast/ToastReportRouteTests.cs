using System;
using RvtMcp.Plugin.Views.Toast;
using Xunit;

namespace RvtMcp.Tests
{
    public class ToastReportRouteTests
    {
        private const string ReportId = "0123456789abcdef0123456789abcdef";
        private const string ReportResult = "{\"report_id\":\"" + ReportId + "\",\"replaced\":false}";

        [Fact]
        public void Report_id_comes_only_from_a_successful_report_task_result()
        {
            Assert.Equal(ReportId, ToastReportRoute.ReportIdFrom("report_task_result", true, ReportResult));
            Assert.Null(ToastReportRoute.ReportIdFrom("report_task_result", false, ReportResult));
            Assert.Null(ToastReportRoute.ReportIdFrom("create_level", true, ReportResult));
            Assert.Null(ToastReportRoute.ReportIdFrom(null, true, ReportResult));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("{}")]
        [InlineData("{\"report_id\":42}")]
        [InlineData("{\"report_id\":{\"id\":\"x\"}}")]
        [InlineData("{\"report_id\":\"not-a-report-id\"}")]
        public void A_missing_or_malformed_report_id_is_not_a_report(string resultJson)
        {
            Assert.Null(ToastReportRoute.ReportIdFrom("report_task_result", true, resultJson));
        }
    }
}
