using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class ListWorksetsHandler : IRevitCommand
    {
        public string Name => "list_worksets";
        public string Description => "List worksets in the active Revit document, optionally including non-type element counts.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""includeElementCounts"":{""type"":""boolean"",""default"":false,""description"":""Include non-type element counts per workset.""}}}";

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
            catch (JsonException ex)
            {
                return CommandResult.Fail($"Invalid JSON parameters: {ex.Message}");
            }

            var includeElementCounts = request.Value<bool?>("includeElementCounts") ?? false;
            var isWorkshared = doc.IsWorkshared;

            if (!isWorkshared)
            {
                return CommandResult.Ok(new
                {
                    isWorkshared = false,
                    activeWorksetId = (long?)null,
                    activeWorksetName = (string)null,
                    includeElementCounts,
                    count = 0,
                    worksets = new WorksetInfo[0]
                });
            }

            var worksetTable = doc.GetWorksetTable();
            var activeWorksetId = GetActiveWorksetId(worksetTable);
            var activeWorksetName = GetActiveWorksetName(worksetTable, activeWorksetId);
            // One pass over the model, not one collector per workset (each view and family has its own workset).
            var countByWorksetId = includeElementCounts ? CountElementsByWorkset(doc) : null;

            var worksets = new FilteredWorksetCollector(doc)
                .ToWorksets()
                .Select(workset => BuildWorksetInfo(workset, countByWorksetId))
                .OrderBy(workset => workset.Kind)
                .ThenBy(workset => workset.Name)
                .ThenBy(workset => workset.Id)
                .ToArray();

            return CommandResult.Ok(new
            {
                isWorkshared = true,
                activeWorksetId,
                activeWorksetName,
                includeElementCounts,
                count = worksets.Length,
                worksets
            });
        }

        private static WorksetInfo BuildWorksetInfo(Workset workset, IDictionary<long, int> countByWorksetId)
        {
            var id = ToValidWorksetId(workset.Id);
            var count = 0;
            countByWorksetId?.TryGetValue(id, out count);

            return new WorksetInfo
            {
                Id = id,
                Name = workset.Name,
                Kind = workset.Kind.ToString(),
                IsOpen = workset.IsOpen,
                IsEditable = workset.IsEditable,
                // As the open model knows it. WorksharingUtils.GetUserWorksetInfo would ask the central model, which
                // blocks Revit until the server answers and covers user worksets only.
                Owner = string.IsNullOrWhiteSpace(workset.Owner) ? null : workset.Owner,
                ElementCount = countByWorksetId == null ? (int?)null : count
            };
        }

        private static long? GetActiveWorksetId(WorksetTable worksetTable)
        {
            try
            {
                var activeId = worksetTable?.GetActiveWorksetId();
                return activeId == null ? (long?)null : ToValidWorksetId(activeId);
            }
            catch
            {
                return null;
            }
        }

        private static string GetActiveWorksetName(WorksetTable worksetTable, long? activeWorksetId)
        {
            if (!activeWorksetId.HasValue)
                return null;

            try
            {
                return worksetTable?.GetWorkset(new WorksetId((int)activeWorksetId.Value))?.Name;
            }
            catch
            {
                return null;
            }
        }

        private static IDictionary<long, int> CountElementsByWorkset(Document doc)
        {
            var counts = new Dictionary<long, int>();
            foreach (var element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                // 0 is a real workset: the default "Workset1" can have it. Only a negative id means none.
                var id = element.WorksetId?.IntegerValue ?? -1;
                if (id < 0)
                    continue;

                counts.TryGetValue(id, out var count);
                counts[id] = count + 1;
            }

            return counts;
        }

        private static long ToValidWorksetId(WorksetId worksetId)
        {
            if (worksetId == null || worksetId.IntegerValue <= 0)
                return 0;

            return worksetId.IntegerValue;
        }

        private class WorksetInfo
        {
            [JsonProperty("id")]
            public long Id { get; set; }

            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("kind")]
            public string Kind { get; set; }

            [JsonProperty("isOpen")]
            public bool IsOpen { get; set; }

            [JsonProperty("isEditable")]
            public bool IsEditable { get; set; }

            [JsonProperty("owner", NullValueHandling = NullValueHandling.Ignore)]
            public string Owner { get; set; }

            [JsonProperty("elementCount", NullValueHandling = NullValueHandling.Ignore)]
            public int? ElementCount { get; set; }
        }
    }
}
