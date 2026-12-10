namespace RvtMcp.Plugin.Handlers
{
    // API-free checks for workflow_sheet_set, shared with unit tests.
    public static class SheetSetInput
    {
        // 'prefix' and 'replace' were accepted but never applied, so a caller asking for renumbering got none.
        public static string RenumberStrategyError(string strategy)
        {
            var value = (strategy ?? "none").Trim().ToLowerInvariant();
            if (value == "none") return null;
            if (value == "prefix" || value == "replace")
                return $"renumber_strategy '{value}' is not implemented; the workflow would not renumber anything. " +
                    "Use 'none', then rename sheet numbers with revit_renumber_sheets.";
            return "renumber_strategy must be 'none'.";
        }
    }
}
