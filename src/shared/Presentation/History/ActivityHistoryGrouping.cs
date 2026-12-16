using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RvtMcp.Plugin.Localization;

namespace RvtMcp.Plugin.Presentation.History
{
    /// <summary>
    /// Represents a contiguous burst of MCP tool calls separated from neighboring bursts by
    /// an idle gap (default 5 minutes) or a session boundary.
    /// </summary>
    public sealed class ActivityBurstGroup : IEquatable<ActivityBurstGroup>
    {
        public int GroupId { get; }
        public DateTime NewestTimestamp { get; }
        public DateTime OldestTimestamp { get; }
        public int Count { get; }
        public bool IsHistorical { get; }
        public string SessionTag { get; }
        public string HeaderLabel { get; }

        public ActivityBurstGroup(
            int groupId,
            DateTime newestTimestamp,
            DateTime oldestTimestamp,
            int count,
            bool isHistorical,
            string sessionTag,
            string headerLabel)
        {
            GroupId = groupId;
            NewestTimestamp = newestTimestamp;
            OldestTimestamp = oldestTimestamp;
            Count = count;
            IsHistorical = isHistorical;
            SessionTag = sessionTag;
            HeaderLabel = headerLabel ?? string.Empty;
        }

        public bool Equals(ActivityBurstGroup other) => other != null && GroupId == other.GroupId;
        public override bool Equals(object obj) => Equals(obj as ActivityBurstGroup);
        public override int GetHashCode() => GroupId;
        public override string ToString() => HeaderLabel;
    }

    /// <summary>
    /// Host-free burst grouping and panel header formatting for the Activities list.
    /// </summary>
    public static class ActivityHistoryGrouping
    {
        public static readonly TimeSpan DefaultGap = TimeSpan.FromMinutes(5);

        public static string FormatCommandsHeader(int shownCount, int totalCount)
        {
            if (shownCount < 0) shownCount = 0;
            if (totalCount < 0) totalCount = 0;
            if (totalCount > 0 && shownCount != totalCount)
                return L.T("history.group.commandsFiltered", ("shown", shownCount), ("total", totalCount));
            return L.T("history.group.commands", ("count", totalCount));
        }

        /// <summary>
        /// Splits entries (sorted newest-first) into contiguous bursts whenever two adjacent
        /// entries are separated by at least <paramref name="gap"/> or belong to different sessions.
        /// </summary>
        public static Dictionary<McpCallEntry, ActivityBurstGroup> AssignGroups(
            IEnumerable<McpCallEntry> entries,
            TimeSpan? gap = null)
        {
            var result = new Dictionary<McpCallEntry, ActivityBurstGroup>();
            if (entries == null) return result;

            var threshold = gap ?? DefaultGap;
            if (threshold < TimeSpan.Zero) threshold = TimeSpan.Zero;

            var ordered = entries
                .Where(e => e != null)
                .OrderByDescending(e => e.Timestamp)
                .ThenByDescending(e => e.Index)
                .ToList();

            if (ordered.Count == 0) return result;

            var bursts = new List<List<McpCallEntry>>();
            var current = new List<McpCallEntry> { ordered[0] };
            bursts.Add(current);

            for (var i = 1; i < ordered.Count; i++)
            {
                var newer = ordered[i - 1];
                var older = ordered[i];
                if (StartsNewBurst(newer, older, threshold))
                {
                    current = new List<McpCallEntry>();
                    bursts.Add(current);
                }
                current.Add(older);
            }

            for (var i = 0; i < bursts.Count; i++)
            {
                var burst = bursts[i];
                var newest = burst[0];
                var oldest = burst[burst.Count - 1];
                var label = FormatBurstHeader(oldest.Timestamp, newest.Timestamp, burst.Count, newest.IsHistorical, newest.SessionTag);
                var group = new ActivityBurstGroup(
                    groupId: i + 1,
                    newestTimestamp: newest.Timestamp,
                    oldestTimestamp: oldest.Timestamp,
                    count: burst.Count,
                    isHistorical: newest.IsHistorical,
                    sessionTag: newest.SessionTag,
                    headerLabel: label);

                foreach (var item in burst)
                    result[item] = group;
            }

            return result;
        }

        public static bool StartsNewBurst(McpCallEntry newer, McpCallEntry older, TimeSpan gap)
        {
            if (newer == null || older == null) return false;
            if (newer.IsHistorical != older.IsHistorical) return true;
            if (newer.IsHistorical && !string.Equals(newer.SessionTag, older.SessionTag, StringComparison.Ordinal))
                return true;
            var delta = newer.Timestamp - older.Timestamp;
            if (delta < TimeSpan.Zero) delta = -delta;
            return delta >= gap;
        }

        public static string FormatBurstHeader(
            DateTime oldest,
            DateTime newest,
            int count,
            bool isHistorical,
            string sessionTag)
        {
            var range = FormatTimeRange(oldest, newest, isHistorical);
            var text = count == 1
                ? L.T("history.burst.headerSingle", ("range", range))
                : L.T("history.burst.header", ("range", range), ("count", count));
            if (isHistorical && !string.IsNullOrEmpty(sessionTag))
                text += L.T("history.footer.session", ("tag", sessionTag));
            return text;
        }

        internal static string FormatTimeRange(DateTime oldest, DateTime newest, bool isHistorical)
        {
            var format = isHistorical || oldest.Date != newest.Date ? "MM-dd HH:mm" : "HH:mm";
            var start = oldest.ToString(format, CultureInfo.InvariantCulture);
            var end = newest.ToString(format, CultureInfo.InvariantCulture);
            return string.Equals(start, end, StringComparison.Ordinal) ? start : start + " – " + end;
        }
    }
}
