using System.Collections.Generic;

namespace RvtMcp.Plugin.Handlers
{
    // API-free: face choice for project_point_onto_face when face_index is omitted, shared with unit tests.
    public static class NearestFace
    {
        /// <summary>Index of the smallest distance; null entries are faces the point could not be projected onto.
        /// Returns -1 when no face took the projection. Ties keep the lower index.</summary>
        public static int Index(IReadOnlyList<double?> distances)
        {
            var best = -1;
            for (var i = 0; i < distances.Count; i++)
            {
                if (distances[i] is double d && (best < 0 || d < distances[best].Value))
                    best = i;
            }
            return best;
        }
    }
}
