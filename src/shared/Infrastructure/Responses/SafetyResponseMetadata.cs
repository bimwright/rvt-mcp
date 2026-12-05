using System;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>Safety receipts survive compaction, including unsuccessful tool results.</summary>
    public static class SafetyResponseMetadata
    {
        public static void Attach(JObject target, JObject source, bool compact = false)
        {
            var capture = source?["_report_capture"] as JObject;
            if (capture != null) target["_report_capture"] = Capture(capture);
            if (source?["_report_captures"] is JArray captures)
            {
                var maximum = compact ? 1 : 32;
                target["_report_captures"] = new JArray(captures.OfType<JObject>().Take(maximum).Select(Capture));
                if (captures.Count > maximum) target["_report_captures_truncated"] = true;
            }
            if (source?.Value<bool?>("_report_captures_truncated") == true) target["_report_captures_truncated"] = true;
            if (compact) target.Remove("task_contract_hint");
            var actualTarget = source?["_target"] as JObject ?? (source?["data"] as JObject)?["_target"] as JObject;
            if (actualTarget != null)
            {
                var stamp = new JObject();
                var keys = compact ? new[] { "target_id", "pid", "host_year", "document_id" }
                    : new[] { "target_id", "pid", "host_year", "process_start_utc", "window_title", "document_id", "document_title", "is_family_document" };
                foreach (var key in keys)
                    if (actualTarget[key] != null)
                    {
                        var value = actualTarget[key].DeepClone();
                        var max = key == "window_title" ? 512 : key == "document_title" ? 256 : 128;
                        if (value.Type == JTokenType.String && (value.Value<string>()?.Length ?? 0) > max)
                            value = new JValue(value.Value<string>().Substring(0, max));
                        stamp[key] = value;
                    }
                target["_target"] = stamp;
            }
            foreach (var key in new[] { "_failure", "_operation" })
            {
                var receipt = source?[key] as JObject ?? (source?["data"] as JObject)?[key] as JObject;
                if (receipt != null) target[key] = Bound(receipt, key == "_failure" ? 16384 : 4096, compact);
            }
            var script = source?["_script"] as JObject ?? (source?["data"] as JObject)?["_script"] as JObject;
            var task = source?["_task"] as JObject ?? (source?["data"] as JObject)?["_task"] as JObject;
            if (script != null) target["_script"] = RvtMcp.Scripting.ScriptTelemetry.BoundScript(script, compact);
            if (task != null) target["_task"] = RvtMcp.Scripting.ScriptTelemetry.BoundTask(task, compact);
            if (!compact && source?["task_contract_hint"]?.Type == JTokenType.String)
                target["task_contract_hint"] = RvtMcp.Scripting.ScriptTelemetry.Safe(source.Value<string>("task_contract_hint"), 256);
            // Dialogs the user handled outside MCP: information only, dropped first when space is short.
            var userDialogs = source?["_userDialogs"] as JObject ?? (source?["data"] as JObject)?["_userDialogs"] as JObject;
            if (userDialogs != null && !compact && Bytes(userDialogs) <= 8192) target["_userDialogs"] = userDialogs.DeepClone();
        }

        private static JObject Capture(JObject receipt)
        {
            var value = new JObject();
            foreach (var key in new[] { "call_id", "client_session", "status" })
                if (receipt[key]?.Type == JTokenType.String)
                    value[key] = receipt.Value<string>(key).Substring(0, Math.Min(64, receipt.Value<string>(key).Length));
            return value;
        }

        public static JObject Bound(JObject receipt, int budget, bool compact = false)
        {
            var result = (JObject)receipt.DeepClone();
            if (result["groups"] is JArray groups)
            {
                if (groups.Count > 20) { result["groups"] = new JArray(groups.Take(20)); result["summaryTruncated"] = true; }
                foreach (var group in ((JArray)result["groups"]).OfType<JObject>())
                    if (group["sampleElementIds"] is JArray ids && ids.Count > 20)
                    { group["sampleElementIds"] = new JArray(ids.Take(20)); result["summaryTruncated"] = true; }
            }
            if (!compact && Bytes(result) <= budget) return result;
            if (!compact && ShrinkDialogs(result) && Bytes(result) <= budget) return result;
            var minimal = new JObject();
            foreach (var key in new[] { "schemaVersion", "operationId", "hostInstanceId", "incidentIds", "modelScopeKey", "action", "execution", "outcome", "mutationApplied", "activeDocumentChanged", "gate", "persistence", "complete", "requiresReview", "messageCount", "observationCoverage", "elementIndex" })
                if (result[key] != null) minimal[key] = result[key].DeepClone();
            minimal["summaryTruncated"] = true;
            // Identifiers are bounded by the producer; still defend against malformed older plugins.
            foreach (var property in minimal.Properties().ToList())
            {
                if (property.Value.Type == JTokenType.String && (property.Value.Value<string>()?.Length ?? 0) > 256)
                    property.Value = property.Value.Value<string>().Substring(0, 256);
                if (property.Value is JArray array && array.Count > 20)
                {
                    property.Value = new JArray(array.Take(20));
                    if (property.Name == "incidentIds") minimal["incidentIdsOmitted"] = true;
                }
            }
            if (Bytes(minimal) > budget && minimal["incidentIds"] is JArray)
            { minimal["incidentIds"] = new JArray(); minimal["incidentIdsOmitted"] = true; }
            return minimal;
        }
        // Long dialog text in another language can exceed the receipt budget; keep the code and the start of the text.
        private static bool ShrinkDialogs(JObject receipt)
        {
            bool changed = false;
            foreach (var dialog in new[] { receipt["dialog"], receipt["blockedBy"]?["dialog"] }.OfType<JObject>())
            {
                dialog.Remove("buttons");
                if (dialog["text"]?.Type == JTokenType.String && (dialog.Value<string>("text")?.Length ?? 0) > 240)
                    dialog["text"] = dialog.Value<string>("text").Substring(0, 228) + " [truncated]";
                changed = true;
            }
            return changed;
        }

        private static int Bytes(JToken value) => Encoding.UTF8.GetByteCount(value.ToString(Formatting.None));
    }
}
