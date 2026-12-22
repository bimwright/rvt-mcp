using System;

namespace RvtMcp.Plugin.Handlers
{
    // API-free preview check for set_project_base_point, shared with unit tests. Live Revit 2027 (2026-12-10):
    // a dry run moving east/west by 417 km gave no warning, then the real call opened Revit's
    // "Project Base Point Moved Too Far" dialog (16 km rule) once per changed coordinate and waited for the user.
    public static class BasePointMoveCheck
    {
        public const double LimitMm = 16000000.0;

        public static string FarMoveWarning(double beforeEastWestMm, double beforeNorthSouthMm, double afterEastWestMm, double afterNorthSouthMm)
        {
            var dx = afterEastWestMm - beforeEastWestMm;
            var dy = afterNorthSouthMm - beforeNorthSouthMm;
            var km = Math.Sqrt(dx * dx + dy * dy) / 1000000.0;
            if (km * 1000000.0 <= LimitMm) return null;
            return FormattableString.Invariant($"This moves the point {km:0.#} km. Revit asks the user to confirm a move over 16 km (\"Project Base Point Moved Too Far\"), ") +
                "possibly once per changed coordinate; the call then waits for that answer.";
        }
    }
}
