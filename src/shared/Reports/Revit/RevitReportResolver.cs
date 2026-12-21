using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtMcp.Plugin.Reports.Binding;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Revit
{
    /// <summary>
    /// Resolves one report's links. Created per report call: it caches the document found for each token, so a
    /// report with many element IDs looks each document up once instead of once per ID (RC-PRF-06b).
    /// </summary>
    public sealed class RevitReportResolver : IReportResolver
    {
        private readonly UIApplication _app;
        private readonly Dictionary<string, Document> _documents = new Dictionary<string, Document>(StringComparer.Ordinal);
        private readonly Dictionary<string, ReportDocument> _described = new Dictionary<string, ReportDocument>(StringComparer.Ordinal);

        public RevitReportResolver(UIApplication app) { _app = app; }

        private Document Find(string token)
        {
            if (token == null) return null;
            if (!_documents.TryGetValue(token, out var document))
                _documents.Add(token, document = DocumentTargetGuard.TryFind(token));
            return document;
        }

        public ReportDocument ActiveDocument
        {
            get
            {
                var document = _app.ActiveUIDocument?.Document;
                return document == null ? null : McpChangeTracker.DescribeForReport(document);
            }
        }

        public ReportDocument FindDocument(string token)
        {
            if (token != null && _described.TryGetValue(token, out var described)) return described;
            var document = Find(token);
            described = document == null ? null : McpChangeTracker.DescribeForReport(document);
            if (token != null) _described[token] = described;
            return described;
        }

        public ReportElement FindElement(string token, long id)
        {
            var document = Find(token);
            if (document == null || !RevitCompat.CanRepresentElementId(id)) return null;
            var element = document.GetElement(RevitCompat.ToElementId(id));
            if (element == null) return null;

            Category categoryObject = null;
            string category = null;
            string name = null;
            try { categoryObject = element.Category; } catch (Exception) { }
            try { category = categoryObject?.Name; } catch (Exception) { }
            try
            {
                name = element.Name;
                if (name != null && name.Length > 120) name = name.Substring(0, 120);
            }
            catch (Exception) { }

            var kind = element is ViewSheet ? ReportElementKinds.Sheet
                : element is View view && !view.IsTemplate ? ReportElementKinds.View
                : element is ElementType ? ReportElementKinds.Type
                : element is Group || element is AssemblyInstance || categoryObject != null ? ReportElementKinds.Element : ReportElementKinds.Other;
            return new ReportElement
            {
                Id = RevitCompat.GetId(element.Id),
                UniqueId = element.UniqueId,
                Kind = kind,
                Category = category,
                Name = name
            };
        }

        public ReportView FindView(string token, long id)
        {
            var document = Find(token);
            if (document == null || !RevitCompat.CanRepresentElementId(id)) return null;
            var view = document.GetElement(RevitCompat.ToElementId(id)) as View;
            return view == null || view.IsTemplate ? null : new ReportView { Id = RevitCompat.GetId(view.Id), UniqueId = view.UniqueId };
        }
    }
}
