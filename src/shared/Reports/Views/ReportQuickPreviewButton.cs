using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using RvtMcp.Plugin.Reports.Presentation;

namespace RvtMcp.Plugin.Reports.Views
{
    using Binding = System.Windows.Data.Binding;

    /// <summary>
    /// Toggle button next to Delete that isolates changed (Added/Modified) elements of the selected report
    /// in the active Revit view, or restores the view back to normal.
    /// </summary>
    internal sealed class ReportQuickPreviewButton : ToggleButton, IDisposable
    {
        private static readonly Geometry EyeIcon = Freeze(new GeometryGroup
        {
            Children =
            {
                Geometry.Parse("M1.5,8 C3.3,4.8 5.4,3.6 8,3.6 C10.6,3.6 12.7,4.8 14.5,8 C12.7,11.2 10.6,12.4 8,12.4 C5.4,12.4 3.3,11.2 1.5,8 Z"),
                new EllipseGeometry(new Point(8, 8), 2.1, 2.1)
            }
        });

        private readonly ReportsViewModel _vm;
        private bool _subscribed;

        public ReportQuickPreviewButton(ReportsViewModel vm, ReportsPalette palette = null)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            Style = (Style)ReportsStyles.DictionaryFor(palette)[ReportsStyles.QuickPreviewButtonKey];
            Command = vm.QuickPreviewCommand;
            Margin = new Thickness(3, 2, 0, 2);
            VerticalAlignment = VerticalAlignment.Center;
            ToolTipService.SetShowOnDisabled(this, true);
            Content = CreateIcon(this);
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            SyncState();
        }

        protected override void OnClick()
        {
            base.OnClick();
            // Keep visual checked state driven by ViewModel / real Revit temporary isolate state.
            SyncState();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_subscribed) return;
            _vm.PropertyChanged += OnChanged;
            _subscribed = true;
            SyncState();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_subscribed) _vm.PropertyChanged -= OnChanged;
            _subscribed = false;
        }

        private void OnChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ReportsViewModel.IsQuickPreviewActive)
                || e.PropertyName == nameof(ReportsViewModel.CanQuickPreview)
                || e.PropertyName == nameof(ReportsViewModel.QuickPreviewTooltip)
                || e.PropertyName == nameof(ReportsViewModel.SelectedReport)
                || e.PropertyName == nameof(ReportsViewModel.SelectedDetail))
            {
                SyncState();
            }
        }

        internal void SyncState()
        {
            IsChecked = _vm.IsQuickPreviewActive;
            var tip = _vm.QuickPreviewTooltip;
            ToolTip = tip;
            AutomationProperties.SetName(this, tip);
        }

        public void Dispose()
        {
            OnUnloaded(null, null);
            Loaded -= OnLoaded;
            Unloaded -= OnUnloaded;
            Command = null;
        }

        private static Viewbox CreateIcon(Control owner)
        {
            var path = new Path
            {
                Data = EyeIcon,
                StrokeThickness = 1.35,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                SnapsToDevicePixels = true
            };
            path.SetBinding(Shape.StrokeProperty, new Binding(nameof(Control.Foreground)) { Source = owner });
            var canvas = new Canvas { Width = 16, Height = 16 };
            canvas.Children.Add(path);
            return new Viewbox { Width = 13.5, Height = 13.5, Child = canvas };
        }

        private static Geometry Freeze(Geometry geometry)
        {
            geometry.Freeze();
            return geometry;
        }
    }
}
