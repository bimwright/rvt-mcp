using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin.Presentation.History
{
    public sealed class ActivityBatchSummary
    {
        public int TotalCommands { get; }
        public int SucceededCount { get; }
        public int FailedCount { get; }
        public int SkippedCount { get; }
        public int UnknownCount { get; }
        public bool RolledBack { get; }
        public bool ContinueOnError { get; }
        public IReadOnlyList<McpCallEntry> Children { get; }

        public ActivityBatchSummary(
            int totalCommands,
            int succeededCount,
            int failedCount,
            int skippedCount,
            bool rolledBack,
            bool continueOnError,
            IReadOnlyList<McpCallEntry> children,
            int unknownCount = 0)
        {
            TotalCommands = totalCommands;
            SucceededCount = succeededCount;
            FailedCount = failedCount;
            SkippedCount = skippedCount;
            UnknownCount = unknownCount;
            RolledBack = rolledBack;
            ContinueOnError = continueOnError;
            Children = children ?? Array.Empty<McpCallEntry>();
        }
    }

    /// <summary>
    /// Host-free parser that expands a <c>batch_execute</c> call's <c>ParamsJson</c> (<c>commands[]</c>)
    /// and <c>ResultJson</c> (<c>results[]</c>) into selectable child <see cref="McpCallEntry"/> items.
    /// Nested <c>batch_execute</c> is blocked by <c>BatchExecutor</c>, so the hierarchy is strictly 2 levels.
    /// </summary>
    public static class ActivityBatchInspector
    {
        public static bool IsBatchCall(McpCallEntry entry) =>
            entry != null
            && !entry.IsBatchChild
            && string.Equals(entry.ToolName, "batch_execute", StringComparison.OrdinalIgnoreCase);

        public static ActivityBatchSummary Inspect(
            McpCallEntry parent,
            Func<string, string> descriptionResolver = null,
            Func<string, string> serverDescriptionResolver = null)
        {
            if (!IsBatchCall(parent) || string.IsNullOrWhiteSpace(parent.ParamsJson))
                return null;

            JObject paramsObj;
            try { paramsObj = JObject.Parse(parent.ParamsJson); }
            catch { return null; }

            var commands = paramsObj["commands"] as JArray;
            if (commands == null || commands.Count == 0)
                return null;

            var continueOnError = ReadBool(paramsObj, "continueOnError") ?? false;
            var rolledBack = false;
            var resultsByIndex = new Dictionary<int, JObject>();
            var hasResultsArray = false;
            string batchLevelError = null;

            if (!string.IsNullOrWhiteSpace(parent.ResultJson))
            {
                try
                {
                    var resObj = JObject.Parse(parent.ResultJson);
                    rolledBack = ReadBool(resObj, "rolledBack") ?? false;
                    if (resObj["results"] is JArray resArr)
                    {
                        hasResultsArray = true;
                        for (var i = 0; i < resArr.Count; i++)
                        {
                            if (resArr[i] is JObject item)
                            {
                                var idx = ReadInt(item, "index") ?? i;
                                if (idx < 0)
                                    batchLevelError = ReadString(item, "error") ?? batchLevelError;
                                else
                                    resultsByIndex[idx] = item;
                            }
                        }
                    }
                }
                catch { }
            }

            var outputIncomplete = !hasResultsArray && (parent.OutputSpilled || parent.OutputTruncated);
            var children = new List<McpCallEntry>(commands.Count);
            var succeeded = 0;
            var failed = 0;
            var skipped = 0;
            var unknown = 0;

            for (var i = 0; i < commands.Count; i++)
            {
                var cmdObj = commands[i] as JObject;
                var cmdName = ReadString(cmdObj, "command");
                if (string.IsNullOrWhiteSpace(cmdName))
                    cmdName = ReadString(cmdObj, "tool") ?? "(unknown)";

                var subParamsToken = cmdObj?["params"];
                var subParamsJson = subParamsToken == null || subParamsToken.Type == JTokenType.Null
                    ? "{}"
                    : JsonConvert.SerializeObject(subParamsToken, Formatting.None);

                var success = parent.Success;
                var isSkipped = false;
                var isUnknown = false;
                string subResultJson = null;
                string subError = null;

                if (resultsByIndex.TryGetValue(i, out var resItem))
                {
                    success = ReadBool(resItem, "ok") ?? false;
                    var dataToken = resItem["data"];
                    if (dataToken != null && dataToken.Type != JTokenType.Null)
                        subResultJson = JsonConvert.SerializeObject(dataToken, Formatting.None);
                    subError = ReadString(resItem, "error");
                    if (success) succeeded++;
                    else failed++;
                }
                else if (batchLevelError != null)
                {
                    success = false;
                    subError = batchLevelError;
                    failed++;
                }
                else if (outputIncomplete)
                {
                    isUnknown = true;
                    success = parent.Success;
                    subError = null;
                    unknown++;
                }
                else if (hasResultsArray)
                {
                    success = false;
                    isSkipped = true;
                    subError = L.T("history.batch.skippedReason");
                    skipped++;
                }
                else if (parent.Success)
                {
                    succeeded++;
                }
                else
                {
                    failed++;
                    subError = parent.ErrorMessage;
                }

                var inputBytes = Encoding.UTF8.GetByteCount(subParamsJson ?? string.Empty);
                var outputBytes = isUnknown
                    ? 0
                    : Encoding.UTF8.GetByteCount((success ? subResultJson : subError) ?? string.Empty);

                children.Add(new McpCallEntry
                {
                    Index = parent.Index,
                    CallId = (parent.CallId ?? "batch") + "#" + (i + 1),
                    Timestamp = parent.Timestamp,
                    ToolName = cmdName,
                    Success = success,
                    DurationMs = 0,
                    ParamsJson = subParamsJson,
                    ResultJson = subResultJson,
                    ErrorMessage = subError,
                    ToolDescription = descriptionResolver?.Invoke(cmdName),
                    ServerDescription = serverDescriptionResolver?.Invoke(cmdName),
                    InputBytes = inputBytes,
                    OutputBytes = isUnknown ? (int?)null : outputBytes,
                    IsHistorical = parent.IsHistorical,
                    SessionTag = parent.SessionTag,
                    BatchParent = parent,
                    BatchChildIndex = i + 1,
                    BatchSkipped = isSkipped,
                    BatchOutcomeUnknown = isUnknown
                });
            }

            return new ActivityBatchSummary(
                commands.Count,
                succeeded,
                failed,
                skipped,
                rolledBack,
                continueOnError,
                children,
                unknown);
        }

        private static string ReadString(JObject obj, string key)
        {
            if (obj == null) return null;
            var token = obj[key];
            return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
        }

        private static bool? ReadBool(JObject obj, string key)
        {
            if (obj == null) return null;
            var token = obj[key];
            return token != null && token.Type == JTokenType.Boolean ? token.Value<bool>() : (bool?)null;
        }

        private static int? ReadInt(JObject obj, string key)
        {
            if (obj == null) return null;
            var token = obj[key];
            if (token == null || token.Type != JTokenType.Integer) return null;
            var val = token.Value<long>();
            return val >= int.MinValue && val <= int.MaxValue ? (int)val : (int?)null;
        }
    }
}
