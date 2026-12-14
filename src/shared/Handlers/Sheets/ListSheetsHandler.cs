using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class ListSheetsHandler : IRevitCommand
    {
        public string Name => "list_sheets";
        public string Description => "List sheets matching filters, with viewport and schedule counts, title blocks, and revisions";

        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""properties"": {
    ""number_filter"": { ""type"": ""string"" },
    ""name_pattern"": { ""type"": ""string"" },
    ""include_revisions"": { ""type"": ""boolean"", ""default"": true },
    ""include_viewports"": { ""type"": ""boolean"", ""default"": false },
    ""include_placeholders"": { ""type"": ""boolean"", ""default"": true },
    ""limit"": { ""type"": ""integer"", ""default"": 1000, ""minimum"": 1, ""maximum"": 10000 }
  }
}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            JObject request;
            try
            {
                request = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
            }
            catch (Exception ex)
            {
                return CommandResult.Fail($"Parameters must be a JSON object: {ex.Message}");
            }

            var numberFilter = request.Value<string>("number_filter") ?? request.Value<string>("numberFilter") ?? "";
            var namePattern = request.Value<string>("name_pattern") ?? request.Value<string>("namePattern") ?? "";
            var includeRevisions = request.Value<bool?>("include_revisions") ?? request.Value<bool?>("includeRevisions") ?? true;
            var includeViewports = request.Value<bool?>("include_viewports") ?? request.Value<bool?>("includeViewports") ?? false;
            var includePlaceholders = request.Value<bool?>("include_placeholders") ?? request.Value<bool?>("includePlaceholders") ?? true;
            var limit = request.Value<int?>("limit") ?? 1000;

            limit = Math.Max(1, Math.Min(limit, 10000));

            var allSheets = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSheet))
                .Cast<ViewSheet>()
                .ToList();

            var filtered = new List<ViewSheet>();
            foreach (var sheet in allSheets)
            {
                if (!includePlaceholders && sheet.IsPlaceholder)
                    continue;

                if (!string.IsNullOrEmpty(numberFilter) && !sheet.SheetNumber.Contains(numberFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.IsNullOrEmpty(namePattern) && !sheet.Name.Contains(namePattern, StringComparison.OrdinalIgnoreCase))
                    continue;

                filtered.Add(sheet);
            }

            var total = filtered.Count;
            var sheetsToReturn = filtered.Take(limit).ToList();
            var limitHit = total > limit;

            var nonPlaceholderSheetIds = new HashSet<long>();
            foreach (var sheet in sheetsToReturn)
            {
                if (!sheet.IsPlaceholder)
                    nonPlaceholderSheetIds.Add(RevitCompat.GetId(sheet.Id));
            }

            // Pre-index schedules and title blocks with two document-wide collectors instead of
            // 2 per-sheet FilteredElementCollector(doc, sheet.Id) calls (which trigger per-sheet
            // view evaluation and time out on large models with 100+ sheets).
            var scheduleCountsBySheet = new Dictionary<long, int>();
            var titleBlocksBySheet = new Dictionary<long, FamilyInstance>();
            if (nonPlaceholderSheetIds.Count > 0)
            {
                foreach (var elem in new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)))
                {
                    try
                    {
                        var instance = elem as ScheduleSheetInstance;
                        if (instance == null || instance.IsTitleblockRevisionSchedule)
                            continue;

                        var ownerId = instance.OwnerViewId;
                        if (ownerId == null || ownerId == ElementId.InvalidElementId)
                            continue;

                        var ownerSheetId = RevitCompat.GetId(ownerId);
                        if (!nonPlaceholderSheetIds.Contains(ownerSheetId))
                            continue;

                        scheduleCountsBySheet.TryGetValue(ownerSheetId, out var count);
                        scheduleCountsBySheet[ownerSheetId] = count + 1;
                    }
                    catch { }
                }

                foreach (var elem in new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_TitleBlocks)
                    .WhereElementIsNotElementType())
                {
                    try
                    {
                        var titleBlock = elem as FamilyInstance;
                        if (titleBlock == null)
                            continue;

                        var ownerId = titleBlock.OwnerViewId;
                        if (ownerId == null || ownerId == ElementId.InvalidElementId)
                            continue;

                        var ownerSheetId = RevitCompat.GetId(ownerId);
                        if (!nonPlaceholderSheetIds.Contains(ownerSheetId) || titleBlocksBySheet.ContainsKey(ownerSheetId))
                            continue;

                        titleBlocksBySheet[ownerSheetId] = titleBlock;
                    }
                    catch { }
                }
            }

            var titleBlockTypeCache = new Dictionary<long, FamilySymbol>();
            var revisionDtoCache = new Dictionary<long, object>();

            var sheetDtos = new List<object>();
            int skipped = 0;

            foreach (var sheet in sheetsToReturn)
            {
                try
                {
                    var sheetId = RevitCompat.GetId(sheet.Id);

                    int viewportCount = 0;
                    if (!sheet.IsPlaceholder)
                    {
                        viewportCount = sheet.GetAllViewports().Count;
                    }

                    int scheduleCount = 0;
                    if (!sheet.IsPlaceholder)
                    {
                        scheduleCountsBySheet.TryGetValue(sheetId, out scheduleCount);
                    }

                    object titleBlockDto = null;
                    if (!sheet.IsPlaceholder && titleBlocksBySheet.TryGetValue(sheetId, out var titleBlockInstance))
                    {
                        var typeId = titleBlockInstance.GetTypeId();
                        var typeIdValue = RevitCompat.GetId(typeId);
                        if (!titleBlockTypeCache.TryGetValue(typeIdValue, out var typeElem))
                        {
                            typeElem = doc.GetElement(typeId) as FamilySymbol;
                            titleBlockTypeCache[typeIdValue] = typeElem;
                        }

                        titleBlockDto = new
                        {
                            instance_id = RevitCompat.GetId(titleBlockInstance.Id),
                            type_id = typeIdValue,
                            family_name = typeElem?.FamilyName ?? "",
                            type_name = typeElem?.Name ?? ""
                        };
                    }

                    // Resolve revisions
                    var revisionIdsList = new List<long>();
                    var revisionsList = new List<object>();
                    if (includeRevisions && !sheet.IsPlaceholder)
                    {
                        ICollection<ElementId> revisionIds = null;
                        try
                        {
                            revisionIds = sheet.GetAllRevisionIds();
                        }
                        catch
                        {
                            try
                            {
                                revisionIds = sheet.GetAdditionalRevisionIds();
                            }
                            catch
                            {
                                revisionIds = new List<ElementId>();
                            }
                        }

                        if (revisionIds != null)
                        {
                            foreach (var revId in revisionIds)
                            {
                                var revIdValue = RevitCompat.GetId(revId);
                                if (!revisionDtoCache.TryGetValue(revIdValue, out var revDto))
                                {
                                    var rev = doc.GetElement(revId) as Revision;
                                    if (rev != null)
                                    {
                                        string revNumber = "";
                                        try
                                        {
                                            revNumber = rev.RevisionNumber;
                                        }
                                        catch { }

                                        revDto = new
                                        {
                                            id = RevitCompat.GetId(rev.Id),
                                            sequence_number = rev.SequenceNumber,
                                            revision_number = revNumber,
                                            description = rev.Description ?? ""
                                        };
                                    }

                                    revisionDtoCache[revIdValue] = revDto;
                                }

                                if (revDto == null) continue;

                                revisionIdsList.Add(revIdValue);
                                revisionsList.Add(revDto);
                            }
                        }
                    }

                    sheetDtos.Add(new
                    {
                        id = sheetId,
                        sheet_number = sheet.SheetNumber,
                        sheet_name = sheet.Name,
                        is_placeholder = sheet.IsPlaceholder,
                        viewport_count = viewportCount,
                        schedule_count = scheduleCount,
                        title_block = titleBlockDto,
                        revision_ids = revisionIdsList,
                        revisions = revisionsList
                    });
                }
                catch
                {
                    skipped++;
                }
            }

            return CommandResult.Ok(new
            {
                total = total,
                returned = sheetDtos.Count,
                limit_hit = limitHit,
                skipped = skipped,
                sheets = sheetDtos
            });
        }
    }
}
