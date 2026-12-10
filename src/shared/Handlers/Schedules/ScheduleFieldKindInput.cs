namespace RvtMcp.Plugin.Handlers
{
    // API-free check of add_schedule_field's field.type, shared with unit tests.
    public static class ScheduleFieldKindInput
    {
        // Neither Revit 2022 nor 2027 has an API that sets a schedule field's formula (ScheduleField has no
        // formula member; AddField takes no formula text), so a formula field could never be created.
        public const string FormulaUnsupported =
            "field.type 'formula' is not supported: the Revit API cannot set a schedule field's formula. " +
            "Add formula fields in Revit (Schedule Properties > Fields > Calculated Value), or use type 'parameter' or 'combined'.";

        // update_schedule_field skips a formula change for the same reason.
        public const string FormulaNotEditable =
            "formula cannot be changed: the Revit API cannot set a schedule field's formula. " +
            "Edit it in Revit (Schedule Properties > Fields > Calculated Value).";

        /// <summary>Returns an error, or null with the lower-case kind ('parameter' or 'combined').</summary>
        public static string Validate(string kind, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrEmpty(kind))
                return "field.type is required: one of 'parameter', 'combined'.";
            var lower = kind.ToLowerInvariant();
            if (lower == "formula")
                return FormulaUnsupported;
            if (lower != "parameter" && lower != "combined")
                return $"field.type must be one of 'parameter', 'combined'. Got '{kind}'.";
            normalized = lower;
            return null;
        }
    }
}
