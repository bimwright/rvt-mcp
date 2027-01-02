using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Revit-free rules of preview_changes: which commands may be previewed, when a workshared model refuses the
    /// preview, what it left borrowed, and the area the images show.
    /// </summary>
    public static class PreviewRules
    {
        /// <summary>Commands whose effect a transaction group rollback fully undoes. Opened tool by tool.</summary>
        public static readonly string[] SupportedCommands = { "move_elements" };

        private const double MinMarginFeet = 1000 / 304.8;
        private const double MarginRatio = 0.25;

        /// <summary>The first reason the list cannot be previewed, or null.</summary>
        public static string CommandError(JArray commands)
        {
            if (commands == null || commands.Count == 0) return "'commands' must be a non-empty array.";
            if (commands.Count > BatchExecutor.MaxCommands)
                return $"preview_changes supports at most {BatchExecutor.MaxCommands} commands (got {commands.Count}).";
            for (var i = 0; i < commands.Count; i++)
            {
                var name = ((commands[i] as JObject)?["command"] as JValue)?.Value as string;
                if (!SupportedCommands.Contains(name?.Trim(), StringComparer.Ordinal))
                    return $"Command at index {i} ('{name}') cannot be previewed; supported: {string.Join(", ", SupportedCommands)}. Nothing was changed.";
                if (!(((commands[i] as JObject)["params"] as JObject)?["elementIds"] is JArray ids)
                    || ids.Count == 0 || ids.Any(id => id.Type != JTokenType.Integer))
                    return $"Command at index {i} needs params.elementIds, a non-empty array of integer ids. Nothing was changed.";
            }
            if (!BatchStepBinding.ValidateStatic(commands, out _, out var bindingError))
                return bindingError + " Nothing was changed.";
            return null;
        }

        /// <summary>The distinct elements the commands name, in order.</summary>
        public static List<long> ElementIds(JArray commands) =>
            ExtractLiteralElementIds(commands);

        /// <summary>
        /// Distinct literal integer element IDs referenced directly in command parameters, in order.
        /// Skips dynamic <c>$step[...]</c> strings and other non-integer entries so ownership
        /// pre-checks never throw before runtime step bindings are resolved.
        /// </summary>
        public static List<long> ExtractLiteralElementIds(JArray commands)
        {
            var result = new List<long>();
            if (commands == null) return result;
            var seen = new HashSet<long>();

            foreach (var item in commands)
            {
                var prms = (item as JObject)?["params"] as JObject;
                if (prms == null) continue;

                AddLiteralIds(prms["elementIds"], seen, result);
                AddLiteralIds(prms["element_ids"], seen, result);
                AddLiteralId(prms["elementId"], seen, result);
                AddLiteralId(prms["element_id"], seen, result);
                AddLiteralId(prms["host_id"], seen, result);
            }

            return result;
        }

        private static void AddLiteralIds(JToken token, HashSet<long> seen, List<long> result)
        {
            if (!(token is JArray arr)) return;
            foreach (var entry in arr)
                AddLiteralId(entry, seen, result);
        }

        private static void AddLiteralId(JToken token, HashSet<long> seen, List<long> result)
        {
            if (!(token is JValue val) || val.Type != JTokenType.Integer || val.Value == null) return;
            long id;
            if (val.Value is long l)
            {
                id = l;
            }
            else if (val.Value is int i)
            {
                id = i;
            }
            else
            {
                var text = val.Value is IFormattable fmt
                    ? fmt.ToString(null, CultureInfo.InvariantCulture)
                    : val.Value.ToString();
                if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                    return;
            }
            if (seen.Add(id))
                result.Add(id);
        }

        /// <summary>An element the user does not own; Holder is who has it now, or null when it is free.</summary>
        public sealed class UnownedElement
        {
            public UnownedElement(long elementId, string holder) { ElementId = elementId; Holder = holder; }

            [JsonProperty("element_id")] public long ElementId { get; }
            [JsonProperty("held_by")] public string Holder { get; }
        }

        /// <summary>
        /// Editing an element borrows it from the central model and a rollback does not return it, so a workshared
        /// preview may only touch elements the user already owns. Returns the refusal, or null. It tells the agent
        /// what was refused, how to get unblocked and when not to call again.
        /// </summary>
        public static string OwnershipError(ICollection<UnownedElement> unowned)
        {
            if (unowned.Count == 0) return null;
            var held = unowned.Where(e => e.Holder != null).GroupBy(e => e.Holder).ToList();
            var free = unowned.Where(e => e.Holder == null).ToList();

            var owners = held.Select(h => $"{IdList(h)} (being edited by {h.Key})").ToList();
            if (free.Count > 0) owners.Add($"{IdList(free)} (not checked out by anyone)");

            var steps = new List<string>();
            if (held.Count > 0)
                steps.Add($"Tell the user who holds the elements. {string.Join(", ", held.Select(h => h.Key))} must synchronize and relinquish them, then the user reloads latest.");
            steps.Add("Ask the user to select the elements in Revit and choose Make Elements Editable, then call this tool again with the same commands.");

            return "TASK: Preview refused; nothing was changed. The model is workshared and the user does not own: " + string.Join("; ", owners) + ".\n"
                + "GUIDANCE: " + string.Join(" ", steps) + "\n"
                + "DO NOT RETRY: until the user confirms they own these elements. Do not run the commands without a preview to get around this.";
        }

        private static string IdList(IEnumerable<UnownedElement> elements)
        {
            var ids = elements.Select(e => e.ElementId).ToList();
            var more = ids.Count - CaptureCropRules.MaxReportedIds;
            return string.Join(", ", ids.Take(CaptureCropRules.MaxReportedIds)) + (more > 0 ? $" and {more} more" : "");
        }

        /// <summary>Elements the user owns after the rollback but did not own before the preview.</summary>
        public static List<long> NewlyOwned(ICollection<long> before, IEnumerable<long> after)
        {
            var known = new HashSet<long>(before);
            return after.Where(id => !known.Contains(id)).ToList();
        }

        /// <summary>What the agent should know about the diff, or null when it speaks for itself.</summary>
        public static string Note(int? changedPixels) =>
            changedPixels == null ? "The two images differ in size, so no diff was made."
            : changedPixels == 0 ? "The change is not visible in this view; choose another view_id." : null;

        /// <summary>The area around every given box with a margin, so the old and the new place are both in the image.</summary>
        public static CaptureCropRules.Box2D Frame(IEnumerable<CaptureCropRules.Box2D> boxes)
        {
            var all = CaptureCropRules.Box2D.Around(boxes.SelectMany(b => new[] { (b.MinX, b.MinY), (b.MaxX, b.MaxY) }));
            var margin = Math.Max(MinMarginFeet, MarginRatio * Math.Max(all.MaxX - all.MinX, all.MaxY - all.MinY));
            return new CaptureCropRules.Box2D(all.MinX - margin, all.MinY - margin, all.MaxX + margin, all.MaxY + margin);
        }
    }
}
