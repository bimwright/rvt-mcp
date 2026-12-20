using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RvtMcp.Plugin.Reports.Presentation;

namespace RvtMcp.Plugin.Reports.Views
{
    /// <summary>
    /// Places the shown changes exactly where a <see cref="WrapPanel"/> would, but builds only the rows near the
    /// visible part of the scroll region. Building every row took most of the time to open a report with many changes.
    /// </summary>
    internal sealed class ReportChangeItemsPanel : Panel
    {
        /// <summary>Rows built above and below the visible part, so a scroll step or a Tab press finds them ready.</summary>
        private const double Margins = 160;
        private static readonly Size Unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);

        private readonly IReadOnlyList<ChangeItemViewModel> _items;
        private readonly Func<ChangeItemViewModel, TextBlock> _createRow;
        private readonly Dictionary<string, Size> _sizeByKind = new Dictionary<string, Size>(StringComparer.Ordinal);
        private readonly List<Size> _sizes = new List<Size>();
        private readonly List<Point> _places = new List<Point>();
        /// <summary>The built rows by item index, in the same order as the children.</summary>
        private readonly SortedList<int, TextBlock> _rows = new SortedList<int, TextBlock>();
        private Size _extent;
        private double _placedWidth = double.NaN, _top, _viewport;
        private int _shown;
        private ScrollViewer _viewer;
        private bool _watching;

        public ReportChangeItemsPanel(IReadOnlyList<ChangeItemViewModel> items, int shown, Func<ChangeItemViewModel, TextBlock> createRow)
        {
            _items = items ?? throw new ArgumentNullException(nameof(items));
            _createRow = createRow ?? throw new ArgumentNullException(nameof(createRow));
            _shown = shown;
            Loaded += (s, e) => { Watch(true); Update(); };
            Unloaded += (s, e) => { Watch(false); _viewer = null; _viewport = 0; };
        }

        /// <summary>How many items the list holds; the ones out of view have a place but no row.</summary>
        public int Shown
        {
            get => _shown;
            set { _shown = value; _placedWidth = double.NaN; InvalidateMeasure(); }
        }

        internal Point PlaceOf(int index) => _places[index];
        internal bool IsBuilt(int index) => _rows.ContainsKey(index);

        protected override Size MeasureOverride(Size availableSize)
        {
            if (availableSize.Width != _placedWidth) Place(availableSize.Width);
            // The part seen last is nearly always right after a resize too; Update corrects it after this layout.
            if (_viewport > 0) BuildVisible();
            foreach (var row in _rows.Values) row.Measure(Unbounded);
            return _extent;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (var row in _rows) row.Value.Arrange(new Rect(_places[row.Key], row.Value.DesiredSize));
            Watch(true);
            return finalSize;
        }

        /// <summary>Another DPI rounds every width differently.</summary>
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            _sizeByKind.Clear();
            _sizes.Clear();
            _placedWidth = double.NaN;
            InvalidateMeasure();
        }

        private void Place(double width)
        {
            _placedWidth = width;
            _places.Clear();
            double x = 0, y = 0, line = 0, widest = 0;
            for (var i = 0; i < _shown; i++)
            {
                if (i == _sizes.Count) _sizes.Add(Measure(_items[i]));
                var size = _sizes[i];
                // The tolerance absorbs the sums of fractional widths at 125% or 175% DPI.
                if (x > 0 && x + size.Width > width + 0.001)
                {
                    y += line;
                    x = line = 0;
                }
                _places.Add(new Point(x, y));
                x += size.Width;
                line = Math.Max(line, size.Height);
                widest = Math.Max(widest, x);
            }
            _extent = new Size(Math.Min(widest, width), y + line);
        }

        /// <summary>Ids use a fixed-width font, so rows with the same category and id length have the same size: one of each kind is measured.</summary>
        private Size Measure(ChangeItemViewModel item)
        {
            var kind = (item.IsDeleted ? "-" : "+") + item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture).Length + " " + item.Category;
            if (_sizeByKind.TryGetValue(kind, out var size)) return size;
            var sample = _createRow(item);
            // In the tree, so it takes the fonts and the layout rounding of its place.
            InternalChildren.Add(sample);
            sample.Measure(Unbounded);
            InternalChildren.Remove(sample);
            return _sizeByKind[kind] = sample.DesiredSize;
        }

        private void Watch(bool on)
        {
            if (on == _watching) return;
            _watching = on;
            // Scrolling, resizing and content changes above all end in a layout; rows added here are laid out before the same frame.
            if (on) LayoutUpdated += OnLayoutUpdated;
            else LayoutUpdated -= OnLayoutUpdated;
        }

        private void OnLayoutUpdated(object sender, EventArgs e) => Update();

        private void Update()
        {
            if (!IsVisible || !IsMeasureValid) return;
            for (var parent = VisualTreeHelper.GetParent(this); _viewer == null && parent != null; parent = VisualTreeHelper.GetParent(parent))
                _viewer = parent as ScrollViewer;
            if (_viewer == null || !_viewer.IsAncestorOf(this)) return;
            _top = -TransformToAncestor(_viewer).Transform(new Point()).Y;
            _viewport = _viewer.ViewportHeight;
            if (BuildVisible()) InvalidateMeasure();
        }

        private bool BuildVisible()
        {
            int first = FirstAt(_top - Margins), last = FirstAt(_top + _viewport + Margins);
            var changed = false;
            for (var i = _rows.Count - 1; i >= 0; i--)
            {
                // The row with the keyboard focus stays: removing it would throw the focus out of the report.
                if (_rows.Keys[i] >= first && _rows.Keys[i] < last || _rows.Values[i].IsKeyboardFocusWithin) continue;
                InternalChildren.RemoveAt(i);
                _rows.RemoveAt(i);
                changed = true;
            }
            for (var index = first; index < last; index++)
            {
                if (_rows.ContainsKey(index)) continue;
                var row = _createRow(_items[index]);
                _rows.Add(index, row);
                InternalChildren.Insert(_rows.IndexOfKey(index), row);
                changed = true;
            }
            return changed;
        }

        /// <summary>The first item placed at or below <paramref name="y"/>.</summary>
        private int FirstAt(double y)
        {
            int low = 0, high = _places.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_places[middle].Y < y) low = middle + 1;
                else high = middle;
            }
            return low;
        }
    }
}
