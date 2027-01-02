using System;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Host-free decision of whether a command ended with a clean rollback of its transaction group(s),
    /// used by <see cref="McpEventHandler"/> when snapshotting change-tracker, report-buffer, and history records.
    /// </summary>
    public static class McpRollbackStatus
    {
        public static bool WasCleanRollback(
            string commandName,
            object resultData,
            bool scopeBatchRolledBack,
            bool hasPartialRollbackLeak)
        {
            if (hasPartialRollbackLeak)
                return false;

            if (string.Equals(commandName, "batch_execute", StringComparison.Ordinal))
                return ReadBool(AsObject(resultData), "rolledBack") == true;

            if (string.Equals(commandName, "capture_view_image", StringComparison.Ordinal)
                || string.Equals(commandName, "preview_changes", StringComparison.Ordinal))
            {
                var groupRolledBack = ReadBool(AsObject(resultData), "group_rolled_back");
                if (groupRolledBack == false)
                    return false;
                return groupRolledBack == true || scopeBatchRolledBack;
            }

            return false;
        }

        private static JObject AsObject(object resultData)
        {
            if (resultData == null) return null;
            if (resultData is JObject existing) return existing;
            try { return JObject.FromObject(resultData); }
            catch { return null; }
        }

        private static bool? ReadBool(JObject obj, string property)
        {
            var token = obj?[property];
            if (token == null || token.Type != JTokenType.Boolean) return null;
            return token.Value<bool>();
        }
    }
}
