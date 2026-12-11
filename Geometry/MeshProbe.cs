using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RevitNwcExportTool.Geometry
{
    internal sealed class MeshProbe : IModelExportContext
    {
        private readonly Document host;
        private readonly Stack<Document> links = new Stack<Document>();
        private readonly Stack<(ElementId Id, int Depth, Element Source)> elements =
            new Stack<(ElementId Id, int Depth, Element Source)>();

        public MeshProbe(Document host)
        {
            this.host = host;
        }

        public bool StartedView { get; private set; }
        public string HostEvidence { get; private set; }
        public string LinkedEvidence { get; private set; }

        public bool Start() => true;
        public void Finish() { }
        public bool IsCanceled() => HostEvidence != null;

        public RenderNodeAction OnViewBegin(ViewNode node)
        {
            StartedView = true;
            links.Clear();
            elements.Clear();
            return RenderNodeAction.Proceed;
        }

        public void OnViewEnd(ElementId elementId) { }

        public RenderNodeAction OnElementBegin(ElementId elementId)
        {
            Document document = links.Count == 0 ? host : links.Peek();
            Element element = elementId == null || elementId == ElementId.InvalidElementId
                ? null : document?.GetElement(elementId);
            elements.Push((elementId, links.Count, IsPhysicalElement(element) ? element : null));
            // Keep traversing link containers so that their model elements can be checked in the linked document.
            return RenderNodeAction.Proceed;
        }

        public void OnElementEnd(ElementId elementId)
        {
            if (elements.Count > 0 && elements.Peek().Depth == links.Count && elements.Peek().Id == elementId)
                elements.Pop();
        }

        public RenderNodeAction OnInstanceBegin(InstanceNode node) => RenderNodeAction.Proceed;
        public void OnInstanceEnd(InstanceNode node) { }

        public RenderNodeAction OnLinkBegin(LinkNode node)
        {
            links.Push(node.GetDocument());
            return RenderNodeAction.Proceed;
        }

        public void OnLinkEnd(LinkNode node)
        {
            if (links.Count == 0)
                return;

            while (elements.Count > 0 && elements.Peek().Depth == links.Count)
                elements.Pop();
            links.Pop();
        }

        public void OnPolymesh(PolymeshTopology mesh)
        {
            if (elements.Count == 0 || mesh.NumberOfFacets == 0 || mesh.NumberOfPoints < 3)
                return;

            var current = elements.Peek();
            if (current.Depth != links.Count || current.Source == null)
                return;

            if (links.Count == 0 && HostEvidence == null)
                HostEvidence = Describe(current.Source);
            else if (links.Count > 0 && LinkedEvidence == null)
                LinkedEvidence = "Связь «" + current.Source.Document.Title + "». " + Describe(current.Source);
        }

        private static bool IsPhysicalElement(Element element)
        {
            if (element == null || element.ViewSpecific || element is ElementType || element is DatumPlane ||
                element is SpatialElement || element is RevitLinkInstance)
            {
                return false;
            }

            Category category = element.Category;
            if (category == null)
                return false;

#if REVIT2024
            long categoryId = category.Id.Value;
#else
            long categoryId = category.Id.IntegerValue;
#endif
            return ModelMeshRules.IsPhysicalCategory(categoryId, category.CategoryType == CategoryType.Model);
        }

        private static string Describe(Element element) =>
            "Категория «" + element.Category.Name + "», ID элемента " + element.Id + ".";

        public RenderNodeAction OnFaceBegin(FaceNode node) => RenderNodeAction.Proceed;
        public void OnFaceEnd(FaceNode node) { }
        public void OnMaterial(MaterialNode node) { }
        public void OnLight(LightNode node) { }
        public void OnRPC(RPCNode node) { }
        public RenderNodeAction OnCurve(CurveNode node) => RenderNodeAction.Skip;
        public RenderNodeAction OnPolyline(PolylineNode node) => RenderNodeAction.Skip;
        public RenderNodeAction OnPoint(PointNode node) => RenderNodeAction.Skip;
        public void OnLineSegment(LineSegment segment) { }
        public void OnPolylineSegments(PolylineSegments segments) { }
        public void OnText(TextNode node) { }
    }
}
