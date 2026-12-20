using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Presentation;

namespace RvtMcp.Plugin.Reports.Views
{
    /// <summary>
    /// "Actual changes" content shared by both modes: a note when there is nothing to list, otherwise the
    /// Added / Modified / Deleted groups per document, each showing at most <see cref="GroupLimit"/> items
    /// at first; each "Show N more" press adds up to <see cref="MoreStep"/> more.
    /// </summary>
    internal sealed class ReportChangesView : StackPanel
    {
        public const int GroupLimit = 200;

        /// <summary>Items added per "Show N more" press, so the scroll bar stays usable in a list of thousands.</summary>
        public const int MoreStep = 1000;

        private readonly ReportsPalette _palette;

        public ReportChangesView(ChangeSectionViewModel changes, ReportsPalette palette = null)
        {
            Changes = changes;
            _palette = palette ?? ReportsPalette.Light;
            if (changes == null) return;
            if (!changes.HasData || Total(changes) == 0) Children.Add(Note(changes.NoteText, _palette.TextSecondary));
            else
            {
                var multiple = changes.Documents.Count >= 2;
                foreach (var document in changes.Documents)
                {
                    if (multiple)
                        Children.Add(new TextBlock { Text = document.Title, FontSize = 11.5, Foreground = _palette.TextSecondary,
                            Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Tag = "ChangeDocumentTitle" });
                    AddGroup(document, document.Added, "reports.changes.group.added");
                    AddGroup(document, document.Modified, "reports.changes.group.modified");
                    AddGroup(document, document.Deleted, "reports.changes.group.deleted");
                }
            }
            if (!string.IsNullOrEmpty(changes.IncompleteText)) Children.Add(Note(changes.IncompleteText, _palette.WarningText));
            if (!string.IsNullOrEmpty(changes.TruncatedText)) Children.Add(Note(changes.TruncatedText, _palette.TextSecondary));
        }

        public ChangeSectionViewModel Changes { get; }

        public static int Total(ChangeSectionViewModel changes) =>
            changes == null ? 0 : changes.AddedCount + changes.ModifiedCount + changes.DeletedCount;

        /// <summary>Count badges for the wide header and the compact chip; groups with zero items have none.</summary>
        public static IEnumerable<Border> Badges(ChangeSectionViewModel changes, ReportsPalette palette = null)
        {
            var p = palette ?? ReportsPalette.Light;
            if (changes == null || !changes.HasData)
            {
                yield return ReportsStyles.Badge(L.T("reports.changes.badge.noData"), p.NeutralBadge);
                yield break;
            }
            if (Total(changes) == 0)
            {
                yield return ReportsStyles.Badge(L.T("reports.changes.badge.none"), p.NeutralBadge);
                yield break;
            }
            if (changes.AddedCount > 0)
                yield return ReportsStyles.Badge(L.T("reports.changes.badge.added", ("count", changes.AddedCount)), p.AddedBadge);
            if (changes.ModifiedCount > 0)
                yield return ReportsStyles.Badge(L.T("reports.changes.badge.modified", ("count", changes.ModifiedCount)), p.ModifiedBadge);
            if (changes.DeletedCount > 0)
                yield return ReportsStyles.Badge(L.T("reports.changes.badge.deleted", ("count", changes.DeletedCount)), p.DeletedBadge);
        }

        private void AddGroup(ChangeDocumentViewModel document, IReadOnlyList<ChangeItemViewModel> items, string titleKey)
        {
            if (items == null || items.Count == 0) return;
            Children.Add(new TextBlock { Text = L.T(titleKey, ("count", items.Count)), FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                Foreground = _palette.TextSecondary, Margin = new Thickness(0, 6, 0, 3) });
            var tooltip = L.T("reports.link.otherModel", ("model", document.Title));
            var list = new ReportChangeItemsPanel(items, System.Math.Min(GroupLimit, items.Count), item => CreateRow(item, tooltip, _palette));
            Children.Add(list);
            if (items.Count <= GroupLimit) return;
            var more = new Button { Style = (Style)ReportsStyles.DictionaryFor(_palette)[ReportsStyles.TextButtonKey],
                Content = MoreLabel(items.Count - GroupLimit), Margin = new Thickness(0, 0, 0, 2) };
            more.Click += (s, e) =>
            {
                list.Shown = System.Math.Min(list.Shown + MoreStep, items.Count);
                if (list.Shown < items.Count) more.Content = MoreLabel(items.Count - list.Shown);
                else Children.Remove(more);
            };
            Children.Add(more);
        }

        private static string MoreLabel(int remaining) =>
            L.T("reports.changes.showMore", ("count", System.Math.Min(MoreStep, remaining)));

        internal static TextBlock CreateRow(ChangeItemViewModel item, string tooltip, ReportsPalette p)
        {
            var text = new TextBlock { Margin = new Thickness(0, 0, 14, 4), DataContext = item };
            var id = new Run(item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                { FontFamily = ReportsStyles.Mono, FontSize = 11.5 };
            if (item.IsDeleted)
            {
                id.Foreground = p.Muted;
                id.TextDecorations = TextDecorations.Strikethrough;
                text.Inlines.Add(id);
            }
            else
            {
                var link = ReportFlowDocumentBuilder.CreateLink(item, item.OpenCommand, tooltip, p);
                link.Inlines.Add(new Run(string.IsNullOrEmpty(item.Category) ? L.T("reports.changes.element") : item.Category));
                id.Foreground = p.TextSecondary;
                text.Inlines.Add(link);
                text.Inlines.Add(new Run(" "));
                text.Inlines.Add(id);
            }
            return text;
        }

        private static TextBlock Note(string text, System.Windows.Media.Brush foreground) => new TextBlock
        {
            Text = text, Foreground = foreground, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 2), Tag = "ChangesNote"
        };
    }
}
