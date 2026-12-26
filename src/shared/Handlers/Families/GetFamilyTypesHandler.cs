using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class GetFamilyTypesHandler : IRevitCommand
    {
        public string Name => "get_available_family_types";
        public string Description => "Get available loadable family types in current project";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""category"":{""type"":""string"",""description"":""Category name filter for loadable families (e.g. Doors, Windows, Furniture; system types like Walls/Floors/Pipes are not listed)""}}}";

        private static readonly Type[] SystemFamilyTypeClasses = new Type[]
        {
            typeof(WallType),
            typeof(FloorType),
            typeof(CeilingType),
            typeof(RoofType),
            typeof(Autodesk.Revit.DB.Plumbing.PipeType),
            typeof(Autodesk.Revit.DB.Mechanical.DuctType),
            typeof(Autodesk.Revit.DB.Electrical.ConduitType),
            typeof(Autodesk.Revit.DB.Electrical.CableTrayType)
        };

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

            var categoryFilter = request.Value<string>("category");

            var collector = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .WhereElementIsElementType();

            var symbols = collector.Cast<FamilySymbol>().Where(fs => !IsInPlaceSymbol(fs)).ToList();

            // An exact category name wins over a substring, so "Columns" does not also list Structural Columns.
            string matchedBy = null;
            HashSet<string> selectedCategories = null;
            if (!string.IsNullOrEmpty(categoryFilter))
            {
                var names = symbols.Select(fs => fs.Category?.Name).Where(n => !string.IsNullOrEmpty(n));
                selectedCategories = new HashSet<string>(CategoryFilterRules.Select(categoryFilter, names, out matchedBy), StringComparer.Ordinal);
            }

            var familyTypes = symbols
                .Where(fs => selectedCategories == null
                             || (fs.Category != null && fs.Category.Name != null && selectedCategories.Contains(fs.Category.Name)))
                .GroupBy(fs => fs.Category?.Name ?? "Uncategorized")
                .Select(g => new
                {
                    category = g.Key,
                    count = g.Count(),
                    types = g.Select(fs => new
                    {
                        typeId = RevitCompat.GetId(fs.Id),
                        familyName = fs.FamilyName,
                        typeName = fs.Name
                    }).ToArray()
                })
                .OrderBy(g => g.category)
                .ToArray();

            var systemNote = BuildSystemFamilyNote(doc, categoryFilter);
            if (systemNote != null)
            {
                return CommandResult.Ok(new
                {
                    totalCategories = familyTypes.Length,
                    totalTypes = familyTypes.Sum(g => g.count),
                    categories = familyTypes,
                    categoryMatchedBy = matchedBy,
                    note = systemNote
                });
            }

            return CommandResult.Ok(new
            {
                totalCategories = familyTypes.Length,
                totalTypes = familyTypes.Sum(g => g.count),
                categories = familyTypes,
                categoryMatchedBy = matchedBy
            });
        }

        private static bool IsInPlaceSymbol(FamilySymbol fs)
        {
            try
            {
                return fs.Family != null && fs.Family.IsInPlace;
            }
            catch
            {
                return false;
            }
        }

        private static string BuildSystemFamilyNote(Document doc, string categoryFilter)
        {
            if (string.IsNullOrWhiteSpace(categoryFilter))
                return null;

            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var typeClass in SystemFamilyTypeClasses)
            {
                try
                {
                    foreach (var elem in new FilteredElementCollector(doc).OfClass(typeClass))
                    {
                        var catName = elem?.Category?.Name;
                        if (!string.IsNullOrEmpty(catName)
                            && catName.IndexOf(categoryFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            matched.Add(catName);
                            break;
                        }
                    }
                }
                catch { }
            }

            if (matched.Count == 0)
                return null;

            var ordered = matched.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray();
            return $"System family types matching '{categoryFilter}' ({string.Join(", ", ordered)}) are omitted because revit_get_available_family_types lists loadable families only. Use revit_list_loaded_families(kindFilter=\"system\", categoryFilter=\"{categoryFilter}\") and revit_list_family_types_in_family to inspect system family types.";
        }
    }
}
