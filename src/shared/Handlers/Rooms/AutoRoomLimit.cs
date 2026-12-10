namespace RvtMcp.Plugin.Handlers
{
    // API-free limit rule for auto_create_rooms_from_walls, shared with unit tests. A dry run reports how many
    // rooms a real run would create; only the real run is refused above the limit (live Revit 2022, 2026-12-10:
    // a dry run with limit 5 was refused for 7 circuits, so the caller could not see the count it needed).
    public static class AutoRoomLimit
    {
        /// <summary>Error for a real run above the limit, otherwise null; warning is set when a dry run is above it.</summary>
        public static string Check(int circuitCount, int limit, bool dryRun, out string warning)
        {
            warning = null;
            if (circuitCount <= limit) return null;
            if (!dryRun)
                return $"Enclosed plan circuit count ({circuitCount}) exceeds the specified limit ({limit}). Raise the limit parameter to proceed.";
            warning = $"{circuitCount} enclosed circuits exceed limit {limit}: candidates lists the first {limit}, and a real run needs limit >= {circuitCount}.";
            return null;
        }
    }
}
