using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Shared capability notes for schedule calculated/combined field authoring.
    /// Revit 2027's public API (verified on a live host, RevitAPI.xml + reflection)
    /// rejects AddField(ScheduleFieldType.Formula/Percentage) and exposes no formula
    /// getter/setter on ScheduleField, so formula fields are UI-only. Combined fields
    /// ARE authorable via ScheduleDefinition.InsertCombinedParameterField with
    /// TableCellCombinedParameterData.Create() segments — reflected here so the same
    /// shared code compiles and degrades honestly on Revit 2022-2024.
    /// </summary>
    internal static class ScheduleFieldCapability
    {
        internal const string FormulaNotAuthorable =
            "The Revit public API cannot create or edit calculated (formula) fields: AddField(ScheduleFieldType.Formula) is rejected and ScheduleField exposes no formula text getter/setter (verified on Revit 2027). Create formula fields in the Revit UI, or use type='combined' for concatenated parameters.";

        internal const string CombinedUnavailable =
            "This Revit version does not expose ScheduleDefinition.InsertCombinedParameterField, so combined-parameter fields cannot be created.";
    }

    /// <summary>
    /// Builds and inserts combined-parameter schedule fields entirely through
    /// reflection. Never names TableCellCombinedParameterData directly: the type
    /// only exists in newer Revit API references and this shared code compiles
    /// for Revit 2022-2027.
    /// </summary>
    internal static class ScheduleCombinedFieldSupport
    {
        internal sealed class SegmentInput
        {
            internal ElementId ParameterId;
            internal string Prefix;
            internal string Separator;
            internal string Suffix;
        }

        internal static bool IsAvailable(ScheduleDefinition definition)
        {
            return FindInsertMethod() != null && TryGetSegmentType() != null;
        }

        /// <summary>
        /// Creates a combined-parameter field at insertIndex with the given segments.
        /// Throws InvalidOperationException with an actionable message on any failure.
        /// </summary>
        internal static ScheduleField Insert(
            ScheduleDefinition definition,
            IList<SegmentInput> segments,
            string name,
            int insertIndex)
        {
            var insert = FindInsertMethod()
                ?? throw new InvalidOperationException(ScheduleFieldCapability.CombinedUnavailable);
            var list = BuildSegmentList(segments);
            Validate(definition, list);

            var field = (ScheduleField)insert.Invoke(definition, new object[] { list, name, insertIndex });
            if (field == null)
                throw new InvalidOperationException("InsertCombinedParameterField returned null; no combined field was created.");
            if (!field.IsCombinedParameterField)
                throw new InvalidOperationException("Revit did not mark the new field as a combined-parameter field.");

            var retained = field.GetCombinedParameters();
            if (retained == null || retained.Count != segments.Count)
                throw new InvalidOperationException(
                    "Revit did not retain all combined segments (requested " + segments.Count
                    + ", retained " + (retained?.Count ?? 0) + ").");

            return field;
        }

        /// <summary>
        /// Replaces the segment list of an existing combined field.
        /// </summary>
        internal static void SetSegments(ScheduleDefinition definition, ScheduleField field, IList<SegmentInput> segments)
        {
            var list = BuildSegmentList(segments);
            Validate(definition, list);
            var setter = typeof(ScheduleField).GetMethod(
                "SetCombinedParameters", BindingFlags.Public | BindingFlags.Instance,
                null, new[] { list.GetType() }, null)
                ?? (typeof(ScheduleField).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .FirstOrDefault(m => m.Name == "SetCombinedParameters" && m.GetParameters().Length == 1))
                ?? throw new InvalidOperationException("ScheduleField.SetCombinedParameters is unavailable in this Revit version.");
            setter.Invoke(field, new object[] { list });
            // Verify the replacement actually took effect: read the segment count back
            // and confirm it matches, so a silently-rejected list cannot report success.
            var appliedCount = field.GetCombinedParameters().Count;
            if (appliedCount != segments.Count)
                throw new InvalidOperationException(
                    "Revit did not apply the new combined segment list (requested " + segments.Count
                    + ", field now has " + appliedCount + ").");
        }

        private static void Validate(ScheduleDefinition definition, IList list)
        {
            var validator = typeof(ScheduleDefinition).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "IsValidCombinedParameters" && m.GetParameters().Length == 1);
            if (validator == null) return;
            var ok = (bool)validator.Invoke(definition, new object[] { list });
            if (!ok)
                throw new InvalidOperationException(
                    "Revit rejected the combined segment list (IsValidCombinedParameters=false). " +
                    "A combined field needs at least two segments; keep prefix/separator/suffix short text.");
        }

        private static IList BuildSegmentList(IList<SegmentInput> segments)
        {
            var segType = TryGetSegmentType()
                ?? throw new InvalidOperationException(ScheduleFieldCapability.CombinedUnavailable);
            var listType = typeof(List<>).MakeGenericType(segType);
            var list = (IList)Activator.CreateInstance(listType);

            foreach (var spec in segments)
            {
                if (spec == null) throw new InvalidOperationException("Combined segment spec must not be null.");
                if (spec.ParameterId == null || spec.ParameterId == ElementId.InvalidElementId)
                    throw new InvalidOperationException("Combined segment requires a valid parameter id.");

                object data = CreateInstance(segType, spec.ParameterId);
                SetProperty(data, "ParamId", spec.ParameterId);
                if (spec.Prefix != null) SetProperty(data, "Prefix", spec.Prefix);
                if (spec.Separator != null) SetProperty(data, "Separator", spec.Separator);
                if (spec.Suffix != null) SetProperty(data, "Suffix", spec.Suffix);
                // TableCellCombinedParameterData has no Truncated/NumberOfCharacters members in
                // any Revit version; truncation is not settable through the API, so the input
                // schema rejects those keys instead of silently dropping them.
                list.Add(data);
            }

            if (list.Count == 0)
                throw new InvalidOperationException("A combined field needs at least one segment.");
            if (list.Count < 2)
                throw new InvalidOperationException(
                    "A combined field needs at least two segments (Revit rejects single-segment lists: " +
                    "IsValidCombinedParameters=false). Use type='parameter' fields for a single parameter.");
            return list;
        }

        private static object CreateInstance(Type segType, ElementId paramId)
        {
            // Some versions expose static TableCellCombinedParameterData.Create() with no parameters.
            var zeroArg = segType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "Create" && m.GetParameters().Length == 0);
            if (zeroArg != null) return zeroArg.Invoke(null, null);

            // Older shapes: Create(ElementId[, ...]) or a matching constructor.
            foreach (var m in segType.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == "Create"))
            {
                var ps = m.GetParameters();
                if (ps.Length == 0 || ps[0].ParameterType != typeof(ElementId)) continue;
                var args = new object[ps.Length];
                args[0] = paramId;
                for (var i = 1; i < ps.Length; i++)
                    args[i] = ps[i].ParameterType == typeof(ElementId) ? (object)ElementId.InvalidElementId
                        : ps[i].HasDefaultValue ? ps[i].DefaultValue
                        : ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null;
                try { return m.Invoke(null, args); } catch { }
            }

            var ctor = segType.GetConstructors().FirstOrDefault(c =>
                c.GetParameters().Length == 1 && c.GetParameters()[0].ParameterType == typeof(ElementId));
            if (ctor != null) return ctor.Invoke(new object[] { paramId });

            throw new InvalidOperationException(
                "No known way to build a combined-parameter segment in this Revit version (expected static Create() or a (ElementId) constructor).");
        }

        private static Type TryGetSegmentType()
        {
            var getter = typeof(ScheduleField).GetMethod(
                "GetCombinedParameters", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (getter == null) return null;
            var returnType = getter.ReturnType;
            if (returnType.IsGenericType) return returnType.GetGenericArguments()[0];
            foreach (var iface in returnType.GetInterfaces())
                if (iface.IsGenericType && iface.GetGenericArguments().Length == 1)
                    return iface.GetGenericArguments()[0];
            return null;
        }

        private static MethodInfo FindInsertMethod()
        {
            return typeof(ScheduleDefinition).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "InsertCombinedParameterField" && m.GetParameters().Length == 3);
        }

        private static void SetProperty(object target, string name, object value)
        {
            var prop = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (prop == null || !prop.CanWrite) return;
            try { prop.SetValue(target, value); }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Setting combined segment " + name + " failed: " + ex.Message);
            }
        }
    }
}
