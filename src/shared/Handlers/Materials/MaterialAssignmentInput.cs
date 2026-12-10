namespace RvtMcp.Plugin.Handlers
{
    // API-free checks for assign_material_to_element, shared with unit tests.
    public static class MaterialAssignmentInput
    {
        // With type mutation allowed the shared type is changed in place, so a duplicate name was silently
        // ignored and every element of that type changed (live Revit 2022, 2026-12-10).
        public static string TypeOptionsError(bool allowTypeMutation, string duplicateTypeName)
            => allowTypeMutation && !string.IsNullOrWhiteSpace(duplicateTypeName)
                ? "duplicateTypeName and allowTypeMutation=true contradict each other: allowTypeMutation changes the existing type for every element that uses it. " +
                  "Omit allowTypeMutation to put the material on a new type named duplicateTypeName, or omit duplicateTypeName to change the shared type."
                : null;
    }
}
