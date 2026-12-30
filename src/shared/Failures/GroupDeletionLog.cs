using System;
using System.Collections.Generic;
using System.Linq;

namespace RvtMcp.Plugin.Failures
{
    /// <summary>
    /// The elements that transactions committed inside a transaction group deleted. On a workshared model Revit reports a group
    /// rollback as done although views, view templates and families that the commit had to borrow stay deleted (measured on
    /// Revit 2027), so after the rollback these ids are looked up again. Kept free of Revit types so the tests can run it.
    /// </summary>
    internal sealed class GroupDeletionLog
    {
        private readonly List<(bool Added, long Id)> _entries = new List<(bool Added, long Id)>();

        /// <summary>The position a group starts at.</summary>
        internal int Mark => _entries.Count;

        internal void Committed(IEnumerable<long> added, IEnumerable<long> deleted)
        {
            foreach (var id in added) _entries.Add((true, id));
            foreach (var id in deleted) _entries.Add((false, id));
        }

        /// <summary>
        /// Closes a rolled-back group: the ids deleted since <paramref name="mark"/> that existed before it and are still missing.
        /// What the group added is meant to be gone. The group's entries are dropped, except the ones still missing.
        /// </summary>
        internal List<long> RolledBack(int mark, Func<long, bool> exists)
        {
            var since = _entries.Skip(mark).ToList();
            _entries.RemoveRange(mark, _entries.Count - mark);
            var added = new HashSet<long>(since.Where(e => e.Added).Select(e => e.Id));
            var missing = since.Where(e => !e.Added && !added.Contains(e.Id)).Select(e => e.Id).Distinct().Where(id => !exists(id)).ToList();
            foreach (var id in missing) _entries.Add((false, id));
            return missing;
        }
    }
}
