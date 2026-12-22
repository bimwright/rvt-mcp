using System;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Writes a Revit parameter and checks that the value was stored. Parameter.Set returns false when Revit
    /// refuses a value, and returns true without storing anything when the value has the wrong storage type,
    /// so a handler that ignores either case reports a write that never happened.
    /// </summary>
    internal static class ParameterWriter
    {
        /// <summary>
        /// Value is a string, int, double or ElementId, already in Revit internal units.
        /// With dryRun every check that needs no write runs and the parameter is left alone.
        /// </summary>
        internal static bool TryWrite(Parameter parameter, object value, bool dryRun, out string error)
        {
            if (!IsWritable(parameter, out error))
                return false;

            var valueType = StorageTypeOf(value);
            if (parameter.StorageType != valueType)
            {
                error = "Parameter stores " + parameter.StorageType + ", not " + valueType + ".";
                return false;
            }

            if (dryRun)
            {
                // Negative ids are Revit's own values, such as "none" or a built-in category.
                if (value is ElementId id && RevitCompat.GetId(id) >= 0 && parameter.Element.Document.GetElement(id) == null)
                    error = "Element " + RevitCompat.GetId(id) + " does not exist in the document.";
                return error == null;
            }

            var before = Read(parameter);
            if (!Set(parameter, value))
            {
                error = "Revit rejected the parameter value.";
                return false;
            }

            if (!Unchanged(parameter, before, value))
                return true;

            // Some parameters report the new value only after a regeneration.
            parameter.Element.Document.Regenerate();
            if (!Unchanged(parameter, before, value))
                return true;

            var kept = Stored(parameter);
            error = "Revit did not store the parameter value; it is still '" + ((string)kept["display"] ?? InvariantNumber.Text(kept["value"])) + "'.";
            return false;
        }

        /// <summary>
        /// Writes text the way Revit's Properties palette reads it, with the project's units and formats.
        /// Number is the value Revit read, in internal units; it is null when the parameter is not a decimal number.
        /// </summary>
        internal static bool TryWriteDisplay(Parameter parameter, string text, bool dryRun, out double? number, out string error)
        {
            number = null;
            if (!IsWritable(parameter, out error))
                return false;

            bool accepted;
            if (!dryRun)
            {
                accepted = parameter.SetValueString(text);
                if (accepted && parameter.StorageType == StorageType.Double)
                    number = parameter.AsDouble();
            }
            else if (parameter.StorageType == StorageType.Double)
            {
                accepted = UnitFormatUtils.TryParse(parameter.Element.Document.GetUnits(), parameter.Definition.GetDataType(), text, out double parsed);
                if (accepted)
                    number = parsed;
            }
            else
            {
                // SetValueString takes numbers only and returns false for a text or element parameter.
                accepted = parameter.StorageType == StorageType.Integer;
            }

            if (!accepted)
                error = "Revit rejected the parameter display value (parsed using active project units and Revit UI locale).";
            return accepted;
        }

        /// <summary>
        /// What Revit holds now: the value in mm, m2, m3 or deg like the read tools ("internal" for a physical kind
        /// without such a unit) and the text its UI shows.
        /// </summary>
        internal static JObject Stored(Parameter parameter)
        {
            var result = Describe(parameter, Read(parameter));
            string display = null;
            try { display = parameter.AsValueString(); }
            catch { }
            result["display"] = display;
            return result;
        }

        /// <summary>A raw value of this parameter with its unit, as in Stored.</summary>
        internal static JObject Describe(Parameter parameter, object raw)
        {
            if (raw is ElementId id)
                return new JObject { ["value"] = RevitCompat.GetId(id) };
            if (!(raw is double number))
                return new JObject { ["value"] = new JValue(raw) };

            ParameterSpecResolver.Resolve(parameter, out _, out var kind);
            if (ParameterUnitConverter.TryConvertFromInternalToCanonical(number, kind, out var converted, out var unit))
                return new JObject { ["value"] = converted, ["unit"] = unit };
            var result = new JObject { ["value"] = number };
            if (kind == ParameterUnitConverter.SpecUnmappedPhysical)
                result["unit"] = "internal";
            return result;
        }

        /// <summary>
        /// Adds the value a dry run would write to a result that reports raw old and new values, so it is raw too.
        /// A null value means that only the write itself can check the display text.
        /// </summary>
        internal static void AddPlan(JObject result, Parameter parameter, object value)
        {
            if (value == null)
            {
                result["note"] = "Revit checks this display text only when it is written.";
                return;
            }

            result["plannedValue"] = value is ElementId id ? new JValue(RevitCompat.GetId(id)) : new JValue(value);
            if (!(value is double number))
                return;
            result["plannedUnit"] = "internal";
            if (Display(parameter, number) is string display)
                result["plannedDisplayValue"] = display;
        }

        /// <summary>Adds the value a dry run would write to a Stored result, in the same unit.</summary>
        internal static void AddPlanned(JObject stored, Parameter parameter, object value)
        {
            stored["planned_value"] = Describe(parameter, value)["value"];
            if (value is double number && Display(parameter, number) is string display)
                stored["planned_display"] = display;
        }

        private static string Display(Parameter parameter, double number)
        {
            try { return UnitFormatUtils.Format(parameter.Element.Document.GetUnits(), parameter.Definition.GetDataType(), number, false); }
            catch { return null; }
        }

        /// <summary>A failed regeneration leaves the transaction unusable, so a loop over elements must not go on after it.</summary>
        internal static bool CanContinueAfter(Exception ex) => !(ex is Autodesk.Revit.Exceptions.RegenerationFailedException);

        private static bool IsWritable(Parameter parameter, out string error)
        {
            error = parameter == null ? "Parameter not found."
                : parameter.IsReadOnly ? "Parameter is read-only."
                : null;
            return error == null;
        }

        private static StorageType StorageTypeOf(object value)
        {
            switch (value)
            {
                case string _: return StorageType.String;
                case int _: return StorageType.Integer;
                case double _: return StorageType.Double;
                case ElementId _: return StorageType.ElementId;
                default: throw new ArgumentException("Unsupported parameter value: " + (value?.GetType().Name ?? "null") + ".");
            }
        }

        private static bool Set(Parameter parameter, object value)
        {
            switch (value)
            {
                case string text: return parameter.Set(text);
                case int number: return parameter.Set(number);
                case double number: return parameter.Set(number);
                default: return parameter.Set((ElementId)value);
            }
        }

        private static object Read(Parameter parameter)
        {
            switch (parameter.StorageType)
            {
                case StorageType.String: return parameter.AsString();
                case StorageType.Integer: return parameter.AsInteger();
                case StorageType.Double: return parameter.AsDouble();
                case StorageType.ElementId: return parameter.AsElementId();
                default: return null;
            }
        }

        // Revit may adjust a value it accepts, so only the old value still being there counts as a failed write.
        private static bool Unchanged(Parameter parameter, object before, object requested)
        {
            var after = Read(parameter);
            return Same(after, before) && !Same(after, requested);
        }

        private static bool Same(object a, object b)
        {
            if (a is double x && b is double y)
                return Math.Abs(x - y) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
            if (a is string || b is string)
                return Normalize(a as string) == Normalize(b as string);
            return Equals(a, b);
        }

        // Revit trims the text it stores.
        private static string Normalize(string text) => (text ?? "").Replace("\r\n", "\n").Trim();
    }
}
