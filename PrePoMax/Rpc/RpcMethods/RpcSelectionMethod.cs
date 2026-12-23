// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using CaeGlobals;
using CaeMesh;
using PrePoMax.Python;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PrePoMax.Rpc
{
    // What the user has picked in the 3D view or selected in the model tree, so that "this face" means something to an agent. It
    // is answered while a dialog or an edit of the CAD mode is open, because that is when a user picks. Nothing is changed. The
    // ids are the ones a selection takes: 1-based for faces and edges, as Query displays them and read_topology gives them.
    public static class RpcSelectionMethod
    {
        // Variables
        // The arguments the method takes; any other is refused before anything is done
        public static readonly string[] Parameters = { };
        private const int MaxNumberOfItems = 100;
        private const int MaxNumberOfDescribedFaces = 8;


        // Static methods
        public static string Execute(RpcRequest request, RpcServer server)
        {
            Controller controller = server.Controller;
            if (controller == null || controller.Model == null)
                throw new RpcException(RpcErrorCode.InternalError, "There is no open model.");
            //
            string target;
            int[] ids = GetPickedIds(controller, server.Form, out target);
            JsonWriter writer = new JsonWriter();
            writer.BeginObject();
            writer.WriteValue("view", ControllerPythonViewGateway.ToViewName(controller.CurrentView));
            string tool = server.Form.GetCadModeToolName(), dialog = server.Form.GetOpenDialogTitle();
            if (tool != null) writer.WriteValue("cadModeTool", tool);
            if (dialog != null) writer.WriteValue("dialog", dialog);
            writer.WriteValue("target", target);
            writer.WriteValue("count", ids.Length);
            FeMesh mesh = controller.CurrentView == ViewGeometryModelResults.Geometry ? controller.Model.Geometry :
                          controller.CurrentView == ViewGeometryModelResults.Model ? controller.Model.Mesh : null;
            writer.BeginArray("items");
            if (target == "geometry" && mesh != null) WriteGeometry(writer, controller, mesh, ids);
            else if (target != "parts") foreach (int id in ids.Take(MaxNumberOfItems)) WriteId(writer, id);
            writer.EndArray();
            if (ids.Length > MaxNumberOfItems) writer.WriteValue("isTruncated", true);
            //
            writer.BeginArray("partNames");
            foreach (string name in GetPartNames(server.Form, target, mesh, ids)) writer.WriteValue(name);
            writer.EndArray();
            writer.BeginArray("treeItems");
            foreach (NamedClass item in server.Form.GetSelectedTreeItems())
            {
                writer.BeginObject();
                writer.WriteValue("type", item.GetType().Name);
                writer.WriteValue("name", item.Name);
                writer.EndObject();
            }
            writer.EndArray();
            writer.EndObject();
            return writer.ToString();
        }
        private static int[] GetPickedIds(Controller controller, FrmMain form, out string target)
        {
            int[] picked = form.GetCadModePickedGeometryIds();
            target = "geometry";
            if (picked != null && picked.Length > 0) return picked;
            // A selection made in another view would switch the view to be resolved
            Selection selection = controller.Selection;
            if (selection == null || selection.Nodes.Count == 0 || selection.CurrentView != (int)controller.CurrentView)
            {
                target = "none";
                return new int[0];
            }
            vtkSelectItem item = selection.SelectItem;
            if (item == vtkSelectItem.Node) target = "nodes";
            else if (item == vtkSelectItem.Element) target = "elements";
            else if (item == vtkSelectItem.Surface) target = "element_faces";
            else if (item == vtkSelectItem.Part) target = "parts";
            return controller.GetSelectionIds();
        }
        private static IEnumerable<string> GetPartNames(FrmMain form, string target, FeMesh mesh, int[] ids)
        {
            string[] names = form.GetCadModePickedPartNames();
            if (names != null) return names;
            if (mesh == null || (target != "geometry" && target != "parts")) return new string[0];
            return ids.Select(id => mesh.GetPartFromId(target == "parts" ? FeMesh.GetPartIdFromGeometryId(id) :
                                                       FeMesh.GetItemTypePartIdsFromGeometryId(id)[2])).
                       Where(part => part != null).Select(part => part.Name).Distinct();
        }
        private static void WriteId(JsonWriter writer, int id)
        {
            writer.BeginObject();
            writer.WriteValue("id", id);
            writer.EndObject();
        }
        private static void WriteGeometry(JsonWriter writer, Controller controller, FeMesh mesh, int[] ids)
        {
            int numOfFaces = 0;
            foreach (int id in ids.Take(MaxNumberOfItems))
            {
                int[] itemTypePartIds = FeMesh.GetItemTypePartIdsFromGeometryId(id);
                GeometryType type = (GeometryType)itemTypePartIds[1];
                BasePart part = mesh.GetPartFromId(itemTypePartIds[2]);
                if (part == null || part.Visualization == null) continue;
                int index = itemTypePartIds[0];
                VisualizationData visualization = part.Visualization;
                //
                writer.BeginObject();
                writer.WriteValue("partName", part.Name);
                writer.WriteValue("partId", part.PartId);
                if (type.IsSurface())
                {
                    writer.WriteValue("kind", "face");
                    writer.WriteValue("id", index + 1);
                    if (visualization.FaceTypes != null) writer.WriteValue("type", visualization.FaceTypes[index].ToString());
                    if (visualization.FaceAreas != null) writer.WriteValue("area", visualization.FaceAreas[index]);
                    CadMode.CadModeFace face = new CadMode.CadModeFace(mesh, part, index);
                    WritePoint(writer, "point", face.Point);
                    WritePoint(writer, "normal", face.Normal);
                    if (numOfFaces++ < MaxNumberOfDescribedFaces) WriteKernelInfo(writer, controller, mesh, part, id);
                }
                else if (type.IsEdge())
                {
                    writer.WriteValue("kind", "edge");
                    writer.WriteValue("id", index + 1);
                    if (visualization.EdgeTypes != null) writer.WriteValue("type", visualization.EdgeTypes[index].ToString());
                    if (visualization.EdgeLengths != null) writer.WriteValue("length", visualization.EdgeLengths[index]);
                    CadMode.CadModeEdge edge = new CadMode.CadModeEdge(mesh, part, index);
                    WritePoint(writer, "start", edge.Start);
                    WritePoint(writer, "end", edge.End);
                }
                else if (type == GeometryType.Vertex)
                {
                    writer.WriteValue("kind", "vertex");
                    int nodeId = visualization.VertexNodeIds[index];
                    writer.WriteValue("id", nodeId);
                    WritePoint(writer, "point", new CadMode.Vector(mesh.Nodes[nodeId].Coor));
                }
                else writer.WriteValue("kind", type.ToString().ToLower());
                writer.EndObject();
            }
        }
        // The radius, and whether the face belongs to a hole or a body, which "make this hole larger" needs
        private static void WriteKernelInfo(JsonWriter writer, Controller controller, FeMesh mesh, BasePart part, int geometryId)
        {
            if (mesh != controller.Model.Geometry || !(part is GeometryPart geometryPart) || !geometryPart.IsCADPart) return;
            //
            string fileName = null;
            try
            {
                int kernelId;
                fileName = controller.WriteCadEditTarget(geometryId, out kernelId);
                foreach (var item in Controller.GetCadEditFaceInfo(fileName, kernelId))
                {
                    if (item.Name == "round") { writer.WriteValue("radius", item.Values[0]); writer.WriteValue("isFillet", true); }
                    else if (item.Name == "cylinder") writer.WriteValue("radius", item.Values[0]);
                    else if (item.Name == "feature") writer.WriteValue("feature", item.Text);
                }
            }
            // A sub-part of a compound has no geometry of its own to ask; the rest of the answer stands
            catch (CaeException) { }
            finally { if (fileName != null) File.Delete(fileName); }
        }
        private static void WritePoint(JsonWriter writer, string name, CadMode.Vector point)
        {
            writer.WriteRawValue(name, "[" + string.Join(", ", point.ToArray().Select(value =>
                                       (Math.Round(value, 6) + 0.0).ToString("R", CultureInfo.InvariantCulture))) + "]");
        }
    }
}
