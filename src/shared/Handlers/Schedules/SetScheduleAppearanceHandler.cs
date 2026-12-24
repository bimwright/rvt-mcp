using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Sets the on-sheet appearance of one schedule: body row height (Revit 2024+), the three text
    /// styles (body, column header, title) and per-column widths. Everything is optional but at
    /// least one change is required, and every value is read back before the transaction commits.
    /// </summary>
    public class SetScheduleAppearanceHandler : IRevitCommand
    {
        public string Name => "set_schedule_appearance";

        public string Description =>
            "Set a schedule's appearance on sheets: body rowHeightMm (Revit 2024+), body/header/title text size in mm, " +
            "and columnWidths as a JSON object keyed by the schedule's actual field names. Values are read back before commit.";

        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""properties"": {
    ""scheduleId"": { ""type"": ""integer"" },
    ""scheduleName"": { ""type"": ""string"" },
    ""rowHeightMm"": { ""type"": ""number"", ""description"": ""Body row height in mm. Revit 2024 and later."" },
    ""bodyTextSizeMm"": { ""type"": ""number"" },
    ""headerTextSizeMm"": { ""type"": ""number"" },
    ""titleTextSizeMm"": { ""type"": ""number"" },
    ""columnWidths"": { ""type"": ""object"", ""description"": ""Field name to width in mm, e.g. {\""Mark\"":74}."" }
  }
}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app?.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            JObject request;
            try
            {
                request = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
            }
            catch (Exception ex)
            {
                return CommandResult.Fail("Parameters must be a JSON object: " + ex.Message);
            }

            var rowHeightMm = ReadNumber(request, "rowHeightMm", "row_height_mm", out var numberError);
            if (numberError != null) return CommandResult.Fail(numberError);
            var bodyTextSizeMm = ReadNumber(request, "bodyTextSizeMm", "body_text_size_mm", out numberError);
            if (numberError != null) return CommandResult.Fail(numberError);
            var headerTextSizeMm = ReadNumber(request, "headerTextSizeMm", "header_text_size_mm", out numberError);
            if (numberError != null) return CommandResult.Fail(numberError);
            var titleTextSizeMm = ReadNumber(request, "titleTextSizeMm", "title_text_size_mm", out numberError);
            if (numberError != null) return CommandResult.Fail(numberError);

            var columnWidthsToken = request["columnWidths"] ?? request["column_widths"];
            JObject columnWidths = null;
            if (columnWidthsToken != null && columnWidthsToken.Type != JTokenType.Null)
            {
                if (columnWidthsToken.Type == JTokenType.String)
                {
                    try { columnWidths = JObject.Parse(columnWidthsToken.Value<string>()); }
                    catch (Exception ex)
                    {
                        return CommandResult.Fail("columnWidths must be a JSON object of field name to width in mm: " + ex.Message);
                    }
                }
                else if (columnWidthsToken is JObject obj)
                {
                    columnWidths = obj;
                }
                else
                {
                    return CommandResult.Fail("columnWidths must be a JSON object of field name to width in mm, e.g. {\"Mark\":74}.");
                }

                if (columnWidths.Count == 0)
                    return CommandResult.Fail("columnWidths is empty; name at least one field.");
            }

            if (!rowHeightMm.HasValue && !bodyTextSizeMm.HasValue && !headerTextSizeMm.HasValue
                && !titleTextSizeMm.HasValue && columnWidths == null)
            {
                return CommandResult.Fail("Nothing to change. Pass at least one of rowHeightMm, bodyTextSizeMm, " +
                                          "headerTextSizeMm, titleTextSizeMm or columnWidths.");
            }

            foreach (var pair in new[]
            {
                ("rowHeightMm", rowHeightMm), ("bodyTextSizeMm", bodyTextSizeMm),
                ("headerTextSizeMm", headerTextSizeMm), ("titleTextSizeMm", titleTextSizeMm)
            })
            {
                if (!pair.Item2.HasValue) continue;
                var value = pair.Item2.Value;
                if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
                    return CommandResult.Fail(pair.Item1 + " must be a finite number greater than zero (mm).");
            }

            var schedule = ScheduleLayoutTarget.Resolve(doc, request, out var resolveError);
            if (schedule == null) return CommandResult.Fail(resolveError);

            var reject = ScheduleLayoutTarget.RejectUnlayoutable(schedule);
            if (reject != null) return CommandResult.Fail(reject);

            var definition = schedule.Definition;
            var fields = new List<ScheduleField>();
            try
            {
                foreach (var fieldId in definition.GetFieldOrder())
                {
                    var field = definition.GetField(fieldId);
                    if (field != null) fields.Add(field);
                }
            }
            catch (Exception ex)
            {
                return CommandResult.Fail("Failed to read schedule fields: " + ex.Message);
            }

            // Resolve every requested column before touching the model, so an unknown name fails
            // the whole call without a partial edit.
            var columnTargets = new List<Tuple<ScheduleField, double>>();
            if (columnWidths != null)
            {
                var unknown = new List<string>();
                var names = fields.Select(SafeFieldName).ToList();

                foreach (var property in columnWidths.Properties())
                {
                    var widthToken = property.Value;
                    if (widthToken.Type != JTokenType.Float && widthToken.Type != JTokenType.Integer)
                        return CommandResult.Fail("columnWidths['" + property.Name + "'] must be a number of millimetres.");

                    var width = widthToken.Value<double>();
                    if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
                        return CommandResult.Fail("columnWidths['" + property.Name + "'] must be greater than zero (mm).");

                    var match = fields.FirstOrDefault(field =>
                        SafeFieldName(field).Equals(property.Name, StringComparison.OrdinalIgnoreCase));
                    if (match == null)
                    {
                        unknown.Add(property.Name);
                        continue;
                    }
                    columnTargets.Add(Tuple.Create(match, width));
                }

                if (unknown.Count > 0)
                {
                    return CommandResult.Fail(
                        "Unknown schedule field" + (unknown.Count == 1 ? "" : "s") + ": " + string.Join(", ", unknown) +
                        ". Available fields: " + ScheduleLayoutContract.DescribeAvailableFields(names) + ".");
                }
            }

            if (rowHeightMm.HasValue && !RowHeightSupported)
                return CommandResult.Fail("rowHeightMm is not supported by this Revit version: ViewSchedule.RowHeight was added in Revit 2024. " +
                                          "Text sizes and column widths are supported on every version.");

            var warnings = new List<string>();
            var rowHeightApplied = false;
            double? rowHeightReadbackMm = null;
            double? bodyTextReadbackMm = null;
            double? headerTextReadbackMm = null;
            double? titleTextReadbackMm = null;
            long? bodyTextTypeId = null;
            long? headerTextTypeId = null;
            long? titleTextTypeId = null;

            using (var tx = new Transaction(doc, "RvtMcp: set schedule appearance"))
            {
                tx.Start();
                try
                {
                    if (rowHeightMm.HasValue)
                    {
                        var applied = TryApplyRowHeight(schedule, rowHeightMm.Value, out var readback, out var rowWarning);
                        rowHeightApplied = applied;
                        rowHeightReadbackMm = readback;
                        if (rowWarning != null) warnings.Add(rowWarning);
                    }

                    if (bodyTextSizeMm.HasValue)
                    {
                        var type = FindOrCreateTextType(doc, bodyTextSizeMm.Value, "Schedule Body", warnings);
                        if (type == null)
                        {
                            if (tx.HasStarted()) tx.RollBack();
                            return CommandResult.Fail("No TextNoteType is available and none could be created for the body text.");
                        }
                        schedule.BodyTextTypeId = type.Id;
                        bodyTextTypeId = RevitCompat.GetId(type.Id);
                        bodyTextReadbackMm = TextSizeMm(type);
                    }

                    if (headerTextSizeMm.HasValue)
                    {
                        var type = FindOrCreateTextType(doc, headerTextSizeMm.Value, "Schedule Header", warnings);
                        if (type == null)
                        {
                            if (tx.HasStarted()) tx.RollBack();
                            return CommandResult.Fail("No TextNoteType is available and none could be created for the column header text.");
                        }
                        schedule.HeaderTextTypeId = type.Id;
                        headerTextTypeId = RevitCompat.GetId(type.Id);
                        headerTextReadbackMm = TextSizeMm(type);
                    }

                    if (titleTextSizeMm.HasValue)
                    {
                        var type = FindOrCreateTextType(doc, titleTextSizeMm.Value, "Schedule Title", warnings);
                        if (type == null)
                        {
                            if (tx.HasStarted()) tx.RollBack();
                            return CommandResult.Fail("No TextNoteType is available and none could be created for the title text.");
                        }
                        schedule.TitleTextTypeId = type.Id;
                        titleTextTypeId = RevitCompat.GetId(type.Id);
                        titleTextReadbackMm = TextSizeMm(type);
                    }

                    foreach (var target in columnTargets)
                        ScheduleColumnWidth.SetMillimeters(target.Item1, target.Item2);

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail("Failed to set schedule appearance: " + ex.Message);
                }
            }

            var columns = columnTargets
                .Select(target => new
                {
                    field = SafeFieldName(target.Item1),
                    requestedWidthMm = Math.Round(target.Item2, 1),
                    widthMm = Math.Round(ScheduleColumnWidth.GetMillimeters(target.Item1), 1)
                })
                .ToArray();

            return CommandResult.Ok(new
            {
                schedule_id = RevitCompat.GetId(schedule.Id),
                schedule_name = schedule.Name,
                rowHeightMm = rowHeightReadbackMm,
                rowHeightApplied,
                bodyText = TextTypeReport(bodyTextTypeId, bodyTextReadbackMm),
                headerText = TextTypeReport(headerTextTypeId, headerTextReadbackMm),
                titleText = TextTypeReport(titleTextTypeId, titleTextReadbackMm),
                columns,
                warnings = warnings.ToArray(),
                error = (string)null
            });
        }

        private static object TextTypeReport(long? typeId, double? sizeMm)
        {
            if (!typeId.HasValue) return null;
            return new { textTypeId = typeId.Value, sizeMm = sizeMm.HasValue ? Math.Round(sizeMm.Value, 2) : (double?)null };
        }

        private static string SafeFieldName(ScheduleField field)
        {
            if (field == null) return string.Empty;
            try { return field.GetName() ?? string.Empty; }
            catch { return string.Empty; }
        }

        private static double TextSizeMm(TextNoteType type)
        {
            var parameter = type.get_Parameter(BuiltInParameter.TEXT_SIZE);
            return parameter == null ? 0 : ScheduleLayoutContract.ToMillimeters(parameter.AsDouble());
        }

        /// <summary>
        /// Finds an existing TextNoteType whose TEXT_SIZE matches the requested size and whose
        /// font/bold/italic style matches the default TextNoteType (avoiding unrelated callout or
        /// bold annotation styles that happen to share the height), or duplicates the default text
        /// type and sets TEXT_SIZE on the copy.
        /// </summary>
        private static TextNoteType FindOrCreateTextType(Document doc, double sizeMm, string typePrefix, List<string> warnings)
        {
            var wantedFeet = ScheduleLayoutContract.ToFeet(sizeMm);
            var types = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().ToList();

            TextNoteType source = null;
            try
            {
                var defaultId = doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
                if (defaultId != null && defaultId != ElementId.InvalidElementId)
                    source = doc.GetElement(defaultId) as TextNoteType;
            }
            catch
            {
                source = null;
            }
            if (source == null) source = types.FirstOrDefault();

            foreach (var type in types)
            {
                var parameter = type.get_Parameter(BuiltInParameter.TEXT_SIZE);
                if (parameter == null) continue;
                if (!ScheduleLayoutContract.TextSizeMatches(ScheduleLayoutContract.ToMillimeters(parameter.AsDouble()), sizeMm))
                    continue;
                if (source == null || MatchesBaseStyle(type, source))
                    return type;
            }

            if (source == null) return null;

            var name = UniqueTypeName(doc, sizeMm, typePrefix);
            var duplicate = source.Duplicate(name) as TextNoteType;
            if (duplicate == null)
            {
                warnings.Add("Could not duplicate the default text type for " + sizeMm.ToString("0.##", CultureInfo.InvariantCulture) + " mm.");
                return null;
            }

            var sizeParameter = duplicate.get_Parameter(BuiltInParameter.TEXT_SIZE);
            if (sizeParameter == null || sizeParameter.IsReadOnly)
            {
                warnings.Add("TextNoteType '" + duplicate.Name + "' does not expose a writable text size; it may not apply " +
                             sizeMm.ToString("0.##", CultureInfo.InvariantCulture) + " mm.");
                return duplicate;
            }

            sizeParameter.Set(wantedFeet);
            var retained = ScheduleLayoutContract.ToMillimeters(sizeParameter.AsDouble());
            if (!ScheduleLayoutContract.TextSizeMatches(retained, sizeMm))
            {
                warnings.Add("Revit retained " + retained.ToString("0.##", CultureInfo.InvariantCulture) +
                             " mm instead of the requested " + sizeMm.ToString("0.##", CultureInfo.InvariantCulture) + " mm for '" + duplicate.Name + "'.");
            }
            return duplicate;
        }

        private static bool MatchesBaseStyle(TextNoteType candidate, TextNoteType reference)
        {
            if (ReferenceEquals(candidate, reference)) return true;

            var candidateFont = ReadStringParam(candidate, BuiltInParameter.TEXT_FONT);
            var referenceFont = ReadStringParam(reference, BuiltInParameter.TEXT_FONT);
            if (!string.IsNullOrEmpty(referenceFont) && !string.IsNullOrEmpty(candidateFont)
                && !string.Equals(candidateFont, referenceFont, StringComparison.OrdinalIgnoreCase))
                return false;

            var candidateBold = ReadIntParam(candidate, BuiltInParameter.TEXT_STYLE_BOLD);
            var referenceBold = ReadIntParam(reference, BuiltInParameter.TEXT_STYLE_BOLD);
            if (candidateBold.HasValue && referenceBold.HasValue && candidateBold.Value != referenceBold.Value)
                return false;

            var candidateItalic = ReadIntParam(candidate, BuiltInParameter.TEXT_STYLE_ITALIC);
            var referenceItalic = ReadIntParam(reference, BuiltInParameter.TEXT_STYLE_ITALIC);
            if (candidateItalic.HasValue && referenceItalic.HasValue && candidateItalic.Value != referenceItalic.Value)
                return false;

            return true;
        }

        private static string ReadStringParam(Element element, BuiltInParameter builtIn)
        {
            try { return element.get_Parameter(builtIn)?.AsString(); }
            catch { return null; }
        }

        private static int? ReadIntParam(Element element, BuiltInParameter builtIn)
        {
            try
            {
                var p = element.get_Parameter(builtIn);
                return p == null ? (int?)null : p.AsInteger();
            }
            catch { return null; }
        }

        private static string UniqueTypeName(Document doc, double sizeMm, string typePrefix)
        {
            var size = sizeMm.ToString("0.##", CultureInfo.InvariantCulture);
            var existing = new HashSet<string>(
                new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<Element>()
                    .Select(element => element.Name ?? string.Empty),
                StringComparer.OrdinalIgnoreCase);

            foreach (var pattern in new[] { typePrefix + " {0}mm", typePrefix + " {0} mm" })
            {
                var candidate = string.Format(CultureInfo.InvariantCulture, pattern, size);
                if (!existing.Contains(candidate)) return candidate;
            }

            for (var suffix = 2; ; suffix++)
            {
                var candidate = typePrefix + " " + size + "mm (" + suffix + ")";
                if (!existing.Contains(candidate)) return candidate;
            }
        }

        /// <summary>
        /// Applies the body row height where the Revit version exposes it. Returns false when the
        /// API has no row-height override (Revit 2022/2023).
        /// </summary>
        private static bool TryApplyRowHeight(ViewSchedule schedule, double rowHeightMm, out double? readbackMm, out string warning)
        {
            readbackMm = null;
            warning = null;
#if REVIT2024_OR_GREATER
            var feet = ScheduleLayoutContract.ToFeet(rowHeightMm);
            schedule.RowHeightOverride = RowHeightOverrideOptions.All;
            schedule.RowHeight = feet;
            readbackMm = ScheduleLayoutContract.ToMillimeters(schedule.RowHeight);
            if (!ScheduleColumnWidthContract.Matches(schedule.RowHeight, feet))
            {
                warning = "Revit retained " + readbackMm.Value.ToString("0.##", CultureInfo.InvariantCulture) +
                          " mm instead of the requested " + rowHeightMm.ToString("0.##", CultureInfo.InvariantCulture) +
                          " mm. Revit ignores a row height smaller than the text it must hold.";
            }
            return true;
#else
            warning = null;
            return false;
#endif
        }

        /// <summary>Whether this Revit version exposes a body row-height override.</summary>
        private static bool RowHeightSupported
        {
            get
            {
#if REVIT2024_OR_GREATER
                return true;
#else
                return false;
#endif
            }
        }

        private static double? ReadNumber(JObject request, string camel, string snake, out string error)
        {
            error = null;
            var token = request[camel] ?? request[snake];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.Float && token.Type != JTokenType.Integer)
            {
                error = camel + " must be a number of millimetres.";
                return null;
            }
            return token.Value<double>();
        }
    }
}
