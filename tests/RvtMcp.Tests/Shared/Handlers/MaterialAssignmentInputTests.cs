using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests
{
    // Live Revit 2022 (2026-12-10): allowTypeMutation=true with duplicateTypeName changed the shared floor type
    // in place (3 floors) and ignored the requested duplicate name.
    public class MaterialAssignmentInputTests
    {
        [Fact]
        public void Type_mutation_with_a_duplicate_name_is_refused()
        {
            var error = MaterialAssignmentInput.TypeOptionsError(true, "MCP Floor Type");
            Assert.StartsWith("duplicateTypeName and allowTypeMutation=true contradict each other", error);
        }

        [Theory]
        [InlineData(true, null)]
        [InlineData(true, " ")]
        [InlineData(false, "MCP Floor Type")]
        [InlineData(false, null)]
        public void Either_option_alone_is_accepted(bool allowTypeMutation, string duplicateTypeName)
        {
            Assert.Null(MaterialAssignmentInput.TypeOptionsError(allowTypeMutation, duplicateTypeName));
        }
    }
}
