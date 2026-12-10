using System;

namespace RvtMcp.Plugin.Handlers
{
    // API-free cross-section rules for create_duct, shared with unit tests. Shapes are ConnectorProfileType names.
    public static class DuctSectionInput
    {
        public const string Round = "Round";
        public const string Rectangular = "Rectangular";

        /// <summary>Returns an error for an invalid size request, otherwise null; requiredShape is the profile the size needs, or null when no size was given.</summary>
        public static string Validate(double? diameter, double? width, double? height, out string requiredShape)
        {
            requiredShape = null;
            if (diameter.HasValue && (width.HasValue || height.HasValue))
                return "Use diameter for a round duct or width and height for a rectangular duct, not both.";
            if (diameter.HasValue)
            {
                if (!(diameter.Value > 0)) return "diameter must be greater than 0 mm.";
                requiredShape = Round;
            }
            else if (width.HasValue || height.HasValue)
            {
                if ((width.HasValue && !(width.Value > 0)) || (height.HasValue && !(height.Value > 0)))
                    return "width and height must be greater than 0 mm.";
                requiredShape = Rectangular;
            }
            return null;
        }

        /// <summary>Error when an explicit duct type cannot take the requested size, otherwise null.</summary>
        public static string ShapeMismatch(string typeName, string typeShape, string requiredShape)
        {
            if (requiredShape == null || string.Equals(typeShape, requiredShape, StringComparison.OrdinalIgnoreCase))
                return null;
            var need = requiredShape == Round ? "diameter needs a Round duct type" : "width and height need a Rectangular duct type";
            return $"Duct type '{typeName}' is {typeShape}; {need}. Pass a matching ductTypeId, or omit it to use the first {requiredShape} type.";
        }

        public static string NoTypeOfShape(string requiredShape)
            => $"No {requiredShape} duct type is loaded in the project. Load one, or pass ductTypeId of a {requiredShape} type.";
    }
}
