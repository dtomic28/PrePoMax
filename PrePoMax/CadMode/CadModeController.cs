// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using CaeGlobals;
using CaeMesh;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using vtkControl.Native;

namespace PrePoMax.CadMode
{
    // The CAD mode of the 3D view: a toolbar in the view, the picked faces and edges are changed by dragging or by typing,
    // and every edit is one command of the history. The mouse messages of the view are filtered, so a press on a handle
    // drags it and every other press still picks or turns the view
    partial class CadModeController : IMessageFilter
    {
        // Variables
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int MK_LBUTTON = 0x0001;
        private const int MK_RBUTTON = 0x0002;
        private const int MK_SHIFT = 0x0004;
        private const int MK_CONTROL = 0x0008;
        private const int MK_MBUTTON = 0x0010;
        private const double ArrowPixels = 80;
        private const double GripPixels = 13;
        private static readonly Color _handleColor = Color.FromArgb(16, 119, 224);
        private static readonly Color _dimensionColor = Color.FromArgb(122, 75, 194);
        private static readonly Color _hoverColor = Color.FromArgb(240, 130, 0);
        //
        private readonly float _scale;
        private readonly FrmMain _form;
        private readonly Controller _controller;
        private readonly vtkControl.vtkControl _vtk;
        private readonly ToolTip _toolTip;
        private readonly CadModePanel _enterPanel, _bar, _values, _hintPanel, _changes;
        private readonly Dictionary<CadModeTool, CadModeButton> _toolButtons;
        private readonly Dictionary<CadModeGroup, CadModeButton> _groupButtons;
        private readonly CadModeButton _undoButton, _extraButton, _okButton, _hintButton;
        private readonly Label[] _labels;
        private readonly CadModeField[] _fields;
        private readonly CadModeField[] _distances;
        private readonly Label _unitLabel, _errorLabel, _hintLabel;
        private readonly Control[] _overlays;
        //
        private bool _active;
        private bool _applying;
        private bool _pickPosted;
        private bool _previewRunning;
        private CadModeTool _tool = CadModeTool.Pull;
        private CadModeEdit _edit;
        private double[] _camera;
        private CadModeReference _hovered;
        // Drag
        private enum DragEnum { None, Arrow, Body, Swallow, Axis, Ring }
        private DragEnum _drag;
        private Point _dragStart;
        private double _dragValue;
        private Vector _dragPosition;


        // Properties
        public bool IsActive { get { return _active; } }
        public bool IsEditing { get { return _active && _edit != null; } }
        private VtkNativeView View { get { return _vtk.NativeHost == null ? null : _vtk.NativeHost.View; } }


        // Constructors
        public CadModeController(FrmMain form, Controller controller, vtkControl.vtkControl vtk)
        {
            _form = form;
            _controller = controller;
            _vtk = vtk;
            _toolTip = new ToolTip();
            _scale = form.DeviceDpi / 96f;
            Func<int, int> px = value => (int)Math.Round(value * _scale);
            //
            _enterPanel = new CadModePanel() { Padding = new Padding(px(2)) };
            CadModeButton enterButton = new CadModeButton("CAD mode", null, new Size(px(92), px(34)));
            enterButton.Font = new Font(form.Font, FontStyle.Bold);
            enterButton.Click += (s, e) => Enter();
            _toolTip.SetToolTip(enterButton, "Change the shape of a solid part in the 3D view");
            _enterPanel.Controls.Add(enterButton);
            // Toolbar
            _bar = new CadModePanel() { Padding = new Padding(px(3)), WrapContents = true };
            _toolButtons = new Dictionary<CadModeTool, CadModeButton>();
            Size buttonSize = new Size(px(60), px(50));
            // The groups are tabs: the tools of one of them are in the bar
            _groupButtons = new Dictionary<CadModeGroup, CadModeButton>();
            foreach (CadModeGroup group in Enum.GetValues(typeof(CadModeGroup)))
            {
                CadModeButton button = new CadModeButton(group.ToString(), null, new Size(px(60), px(50)));
                button.Font = new Font(form.Font, FontStyle.Bold);
                button.Click += (s, e) => RunSafe(() => { if (Commit()) SetGroup(group); });
                _groupButtons.Add(group, button);
                _bar.Controls.Add(button);
            }
            foreach (var item in _tools)
            {
                CadModeTool tool = item.Tool;
                Size size = new Size(Math.Max(buttonSize.Width, TextRenderer.MeasureText(item.Name, form.Font).Width + px(6)), buttonSize.Height);
                CadModeButton button = new CadModeButton(item.Name, (g, p) => CadModeIcons.Draw(tool, g, p), size);
                if (tool == CadModeTool.Select) button.Margin = new Padding(px(8), 0, 0, 0);
                button.Click += (s, e) => RunSafe(() => SetTool(tool));
                _toolTip.SetToolTip(button, item.Hint + (item.Key == Keys.None ? "" : " (" + item.Key + ")"));
                _toolButtons.Add(tool, button);
                _bar.Controls.Add(button);
            }
            _undoButton = new CadModeButton("Undo", CadModeIcons.DrawUndo, buttonSize) { Margin = new Padding(px(8), 0, 0, 0) };
            _undoButton.Click += (s, e) => RunSafe(Undo);
            _toolTip.SetToolTip(_undoButton, "Undo (Ctrl+Z)");
            CadModeButton doneButton = new CadModeButton("Done", null, buttonSize) { Dark = true, Margin = new Padding(px(4), 0, 0, 0) };
            doneButton.Font = enterButton.Font;
            doneButton.Click += (s, e) => RunSafe(Exit);
            _toolTip.SetToolTip(doneButton, "Leave the CAD mode (Esc)");
            _bar.Controls.Add(_undoButton);
            _bar.Controls.Add(doneButton);
            // Values
            _values = new CadModePanel() { Padding = new Padding(px(5)) };
            _values.WrapContents = true;
            _values.MaximumSize = new Size(px(640), 0);
            _labels = new Label[5];
            _fields = new CadModeField[5];
            for (int i = 0; i < 5; i++)
            {
                _labels[i] = CreateLabel(px);
                _fields[i] = new CadModeField(px(62)) { Margin = new Padding(0, px(3), px(4), 0) };
                _fields[i].ValueTyped += ValuesTyped;
                _values.Controls.Add(_labels[i]);
                _values.Controls.Add(_fields[i]);
            }
            _unitLabel = CreateLabel(px);
            _extraButton = new CadModeButton("Through", null, new Size(px(60), px(28))) { Margin = new Padding(px(4), 0, 0, 0), Outlined = true };
            _extraButton.Click += (s, e) => RunSafe(ExtraClicked);
            _okButton = new CadModeButton("OK", null, new Size(px(40), px(28))) { Checked = true };
            _okButton.Margin = new Padding(px(4), 0, 0, 0);
            _okButton.Click += (s, e) => RunSafe(() => Commit(true));
            _toolTip.SetToolTip(_okButton, "Apply (Enter)");
            _errorLabel = CreateLabel(px);
            _errorLabel.ForeColor = Color.FromArgb(179, 35, 26);
            _errorLabel.MaximumSize = new Size(px(420), 0);
            _values.Controls.AddRange(new Control[] { _unitLabel, _extraButton, _okButton, _errorLabel });
            _values.SetFlowBreak(_okButton, true);
            // Distances on the dimension lines
            _distances = new CadModeField[2];
            for (int i = 0; i < 2; i++)
            {
                int axis = i;
                _distances[i] = new CadModeField(px(62)) { Visible = false, ForeColor = _dimensionColor, TextAlign = HorizontalAlignment.Center };
                _distances[i].AccessibleName = "Distance " + (i + 1);
                _distances[i].ValueTyped += () => DistanceTyped(axis);
            }
            // Hint
            _hintPanel = new CadModePanel() { Padding = new Padding(px(6), px(2), px(6), px(2)), BackColor = Color.FromArgb(40, 40, 40) };
            _hintLabel = CreateLabel(px);
            _hintLabel.ForeColor = Color.White;
            _hintPanel.Controls.Add(_hintLabel);
            // What Enter would do with the picked parts or faces, for the mouse
            _hintButton = new CadModeButton("OK", null, new Size(px(72), px(26))) { Checked = true, Visible = false };
            _hintButton.Margin = new Padding(px(6), px(1), 0, px(1));
            _hintButton.Click += (s, e) => RunSafe(() => { if (_tool == CadModeTool.Fill) FillPicked(); else RunPartsTool(); });
            _hintPanel.Controls.Add(_hintButton);
            //
            // Changes
            _changes = new CadModePanel() { Padding = new Padding(px(2)), FlowDirection = FlowDirection.TopDown };
            //
            _overlays = new Control[] { _enterPanel, _bar, _values, _distances[0], _distances[1], _hintPanel, _changes };
            foreach (Control overlay in _overlays)
            {
                _vtk.Parent.Controls.Add(overlay);
                overlay.BringToFront();
            }
            Application.Idle += Application_Idle;
            _form.Disposed += (s, e) => Application.Idle -= Application_Idle;
        }
        private static Label CreateLabel(Func<int, int> px)
        {
            return new Label() { AutoSize = true, Margin = new Padding(px(3), px(6), px(3), px(3)) };
        }


        // Methods
        [DllImport("user32.dll")]
        private static extern IntPtr SetCapture(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr GetFocus();
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam);

        // Mode
        private void Application_Idle(object sender, EventArgs e)
        {
            if (_applying || _form.IsDisposed || View == null) return;
            //
            if (!_active)
            {
                bool visible = _vtk.Visible && _form.CanStartCadMode() && HasEditablePart();
                if (visible != _enterPanel.Visible) _enterPanel.Visible = visible;
                if (visible) PlaceEnterPanel();
                return;
            }
            if (IsWaitingForDialog()) return;
            // A command of an automation call may have left the geometry
            if (_controller.CurrentView != ViewGeometryModelResults.Geometry) { CancelEdit(); Exit(); return; }
            if (_edit == null) SetPicking();
            bool canUndo = _edit != null || _controller.CanUndoCadEdit;
            if (_undoButton.Enabled != canUndo) _undoButton.Enabled = canUndo;
            ShowChanges();
            // The view was turned, moved, zoomed or resized
            double[] camera = View.GetCamera().Concat(new double[] { _vtk.Left, _vtk.Top, _vtk.Width, _vtk.Height }).ToArray();
            if (_camera == null || !_camera.SequenceEqual(camera))
            {
                _camera = camera;
                PlaceOverlays();
                if (_edit != null) Draw();
            }
        }
        private bool HasEditablePart()
        {
            return _controller.Model != null && _controller.Model.Geometry != null &&
                   _controller.Model.Geometry.Parts.Values.Any(part => part is GeometryPart geometryPart && geometryPart.IsCADPart);
        }
        private void Enter()
        {
            RunSafe(() =>
            {
                if (_active || !_form.CanStartCadMode()) return;
                if (_controller.IsExplodedViewActive())
                    throw new CaeException("Turn the exploded view off before you start the CAD mode.");
                //
                _controller.ClearAllSelection();
                _form.SetCadModeActive(true);
                _controller.BeginCadEditUndo();
                _active = true;
                _camera = null;
                _enterPanel.Visible = false;
                _bar.Visible = true;
                _hintPanel.Visible = true;
                Application.AddMessageFilter(this);
                SetGroup(CadModeGroup.Shape);
                SetTool(CadModeTool.Pull);
                _vtk.Focus();
            });
        }
        private void Exit()
        {
            if (!_active || !Commit()) return;
            //
            _active = false;
            Application.RemoveMessageFilter(this);
            _bar.Visible = false;
            _hintPanel.Visible = false;
            _changes.Visible = false;
            _controller.EndCadEditUndo();
            _controller.ClearAllSelection();
            _form.SetCadModeActive(false);
            _vtk.Focus();
        }
        private void SetPicking()
        {
            if (IsPickingParts)
            {
                if (_controller.SelectBy != vtkSelectBy.GeometryPart) _controller.SelectBy = vtkSelectBy.GeometryPart;
                if (_controller.SelectItem != vtkSelectItem.Part) _controller.SelectItem = vtkSelectItem.Part;
                return;
            }
            // A click near an edge means the edge only where an edge can be changed
            bool takesEdges = !_picksTarget &&
                              (_tool == CadModeTool.Pull || _tool == CadModeTool.Fillet || _tool == CadModeTool.Chamfer);
            vtkSelectItem item = takesEdges ? vtkSelectItem.Geometry : vtkSelectItem.GeometrySurface;
            if (_controller.SelectBy != vtkSelectBy.Geometry) _controller.SelectBy = vtkSelectBy.Geometry;
            if (_controller.SelectItem != item) _controller.SelectItem = item;
        }
        private void ShowHint(string text = null, bool isError = false, string buttonText = null)
        {
            _hintButton.Visible = buttonText != null;
            if (buttonText != null) { _hintButton.Text = _hintButton.AccessibleName = buttonText; _hintButton.Invalidate(); }
            _hintLabel.Text = text ?? GetTool(_tool).Hint;
            _hintPanel.BackColor = isError ? Color.FromArgb(163, 38, 30) : Color.FromArgb(40, 40, 40);
            PlaceOverlays();
        }
        // An edit that is refused says why in the view; anything else is a fault and is shown as everywhere
        private void RunSafe(Action action)
        {
            try { action(); }
            catch (CaeException ex) { ShowError(ex.Message); }
            catch (Exception ex) { ExceptionTools.Show(_form, ex); }
        }
        private void ShowError(string text)
        {
            if (_active) ShowHint(text, true);
            else MessageBoxes.ShowError(text);
        }

        // Pick
        public void SelectionChanged(int[] ids)
        {
            if (!_active || _applying || _isInDialog || _pickPosted || ids == null || ids.Length == 0) return;
            // The view finishes the pick first
            _pickPosted = true;
            _form.BeginInvoke((Action)(() =>
            {
                _pickPosted = false;
                if (_active) RunSafe(HandlePick);
            }));
        }
        private void HandlePick()
        {
            int[] ids = _controller.GetSelectionIds();
            if (ids.Length == 0) return;
            if (HandleToolPick(ids)) return;
            int[] faceIds = ids.Where(id => GetGeometryType(id).IsSurface()).ToArray();
            int[] edgeIds = ids.Where(id => GetGeometryType(id).IsEdge()).ToArray();
            bool isAdding = (Control.ModifierKeys & Keys.Shift) == Keys.Shift;
            double? value = _edit == null || !isAdding ? (double?)null : _edit.Value;
            bool isTouched = isAdding && _edit != null && _edit.IsTouched;
            CloseEdit();
            ShowHint();
            //
            if (_tool == CadModeTool.Select) { if (faceIds.Length > 0) ShowHint(Describe(faceIds)); }
            else if (_tool == CadModeTool.Fill)
            {
                if (faceIds.Length > 0 && !isAdding) FillPicked();
                else if (faceIds.Length > 0) ShowHint(faceIds.Length + " faces. Pick more, or press Enter.", false, "Fill");
            }
            else if (_tool == CadModeTool.Fillet || _tool == CadModeTool.Chamfer || (faceIds.Length == 0 && edgeIds.Length > 0))
            {
                if (edgeIds.Length > 0) StartEdge(edgeIds, value);
            }
            else if (faceIds.Length == 0) return;
            else if (_tool == CadModeTool.Pull) StartPull(faceIds, value);
            else if (_tool == CadModeTool.Move) StartMove(faceIds);
            else StartBody(faceIds);
            // The value set for the first edge or face is meant for the added one as well
            if (isTouched && _edit != null) _edit.IsTouched = true;
        }
        private static GeometryType GetGeometryType(int geometryId)
        {
            return (GeometryType)FeMesh.GetItemTypePartIdsFromGeometryId(geometryId)[1];
        }
        private BasePart GetPart(int geometryId)
        {
            return _controller.Model.Geometry.GetPartFromId(FeMesh.GetItemTypePartIdsFromGeometryId(geometryId)[2]);
        }
        private CadModeFace GetFace(int geometryId)
        {
            return new CadModeFace(_controller.Model.Geometry, GetPart(geometryId),
                                   FeMesh.GetItemTypePartIdsFromGeometryId(geometryId)[0]);
        }
        private string Describe(int[] faceIds)
        {
            if (faceIds.Length > 1) return faceIds.Length + " faces. Press Delete to remove them.";
            //
            BasePart part = GetPart(faceIds[0]);
            int faceId = FeMesh.GetItemTypePartIdsFromGeometryId(faceIds[0])[0];
            string unit = _controller.Model.UnitSystem.LengthUnitAbbreviation;
            string type = part.Visualization.FaceTypes == null ? "Face" : part.Visualization.FaceTypes[faceId].ToString();
            return type + " of " + part.Name + ", area " + part.Visualization.FaceAreas[faceId].ToString("G5") + " " + unit +
                   "². Press Delete to remove a hole, a fillet or a body.";
        }
        private void FillPicked()
        {
            CadEdit edit = new CadEdit();
            edit.Operation = CadEditOperationEnum.Fill;
            edit.CreationIds = _controller.GetSelectionIds();
            edit.CreationData = _controller.Selection.DeepCopy(true, false);
            if (edit.CreationIds.Length == 0) return;
            //
            try { Apply(edit, null); }
            finally { _controller.ClearAllSelection(); }
        }

        // Start of an edit
        private CadModeEdit CreateEdit(CadModeValue kind, CadEditOperationEnum operation, int[] ids, Vector start)
        {
            CadModeEdit edit = new CadModeEdit(kind, operation, start);
            edit.GeometryIds = ids;
            edit.KernelIds = _controller.GetCadEditKernelIds(ids);
            edit.Selection = _controller.Selection.DeepCopy(true, false);
            edit.PartName = GetPart(ids[0]).Name;
            if (ids.Any(id => GetPart(id).Name != edit.PartName)) throw new CaeException("Pick the faces or edges of one part only.");
            edit.InputFileName = _controller.WriteCadEditInput(edit.PartName);
            return edit;
        }
        private void StartPull(int[] ids, double? value)
        {
            CadModeFace face = GetFace(ids[0]);
            CadModeEdit edit = CreateEdit(CadModeValue.Distance, CadEditOperationEnum.Pull, ids, face.Point);
            edit.Face = face;
            edit.HandlePoint = face.Point;
            edit.HandleDirection = face.Normal;
            if (!face.IsPlane && ids.Length == 1)
            {
                foreach (var item in Controller.GetCadEditFaceInfo(edit.InputFileName, edit.KernelIds[0]))
                {
                    if (item.Name == "cylinder")
                    {
                        edit.Kind = CadModeValue.Diameter;
                        edit.Value = edit.FirstValue = Math.Round(2 * item.Values[0], 6);
                    }
                    else if (item.Name == "round")
                    {
                        edit.Kind = CadModeValue.Radius;
                        edit.Operation = CadEditOperationEnum.Round;
                        edit.Value = edit.FirstValue = Math.Round(item.Values[0], 6);
                        // A larger radius takes an outer corner in and fills an inner one
                        if (face.IsConvex) edit.HandleDirection = face.Normal * -1;
                    }
                }
            }
            if (value.HasValue && edit.Kind == CadModeValue.Distance) edit.Value = value.Value;
            Open(edit);
        }
        private void StartEdge(int[] ids, double? value)
        {
            CadEditOperationEnum operation = _tool == CadModeTool.Chamfer ? CadEditOperationEnum.Chamfer : CadEditOperationEnum.Fillet;
            int edgeId = FeMesh.GetItemTypePartIdsFromGeometryId(ids[ids.Length - 1])[0];
            BasePart part = GetPart(ids[ids.Length - 1]);
            CadModeEdge edge = new CadModeEdge(_controller.Model.Geometry, part, edgeId);
            Vector[] middle = edge.Segments[edge.Segments.Count / 2];
            Vector point = edge.Segments.Count % 2 == 0 ? middle[0] : (middle[0] + middle[1]) * 0.5;
            Vector direction = new Vector();
            double size = 0;
            for (int i = 0; i < part.Visualization.FaceCount; i++)
            {
                if (!part.Visualization.FaceEdgeIds[i].Contains(edgeId)) continue;
                CadModeFace face = new CadModeFace(_controller.Model.Geometry, part, i);
                Vector[] nearest = face.Triangles.OrderBy(c => (CadModeFace.GetMiddle(c) - point).Length).First();
                direction += CadModeFace.GetNormal(nearest).Normalized;
                double extent = Math.Sqrt(part.Visualization.FaceAreas[i]);
                size = size == 0 ? extent : Math.Min(size, extent);
            }
            CadModeEdit edit = CreateEdit(CadModeValue.EdgeSize, operation, ids, point);
            edit.HandlePoint = point;
            edit.HandleDirection = direction.Normalized;
            edit.Value = value ?? GetNiceValue(0.1 * size);
            Open(edit);
        }
        private void StartBody(int[] ids)
        {
            int id = ids[ids.Length - 1];
            CadModeFace face = GetFace(id);
            if (!face.IsPlane) throw new CaeException("Click a flat face to place it on.");
            // The body stands where the face was clicked
            Vector origin, direction;
            GetRay(_lastClick, out origin, out direction);
            double distance = face.Intersect(origin, direction);
            Vector position = double.IsInfinity(distance) ? face.Point : origin + direction * distance;
            //
            bool isBox = _tool == CadModeTool.Box;
            CadModeEdit edit = CreateEdit(isBox ? CadModeValue.Box : CadModeValue.Cylinder, isBox ? CadEditOperationEnum.AddBox :
                                          CadEditOperationEnum.AddCylinder, new int[] { id }, position);
            edit.Face = face;
            edit.HandleDirection = face.Normal;
            edit.Axes = GetFreeAxes(face.Normal);
            edit.SetReferences(face.Edges, true);
            double[] extents = edit.Axes.Select(axis =>
            {
                IEnumerable<double> values = face.Triangles.SelectMany(c => c).Select(p => p.Dot(axis));
                return values.Max() - values.Min();
            }).ToArray();
            edit.Value = edit.Value2 = edit.Height = GetNiceValue(0.25 * Math.Min(Math.Sqrt(face.Triangles.Sum(
                                                                  c => CadModeFace.GetNormal(c).Length / 2)), extents.Min() * 2));
            // Round distances are easier to correct than those of a click
            double step = GetStep();
            for (int i = 0; i < 2; i++) edit.SetDistance(i, Math.Round(edit.GetDistance(i) / step) * step);
            _controller.ClearAllSelection();
            Open(edit);
        }
        private void StartMove(int[] ids)
        {
            int id = ids[ids.Length - 1];
            CadModeFace picked = GetFace(id);
            CadModeEdit first = CreateEdit(CadModeValue.Move, CadEditOperationEnum.Move, new int[] { id }, picked.Point);
            var info = Controller.GetCadEditFaceInfo(first.InputFileName, first.KernelIds[0]);
            if (!info.Any(item => item.Name == "feature"))
            {
                first.DeleteInputFile();
                throw new CaeException("Only a hole or a body that stands free inside a flat face can be moved.");
            }
            // A hole through the part opens on two faces; it is measured on the one that is seen
            Vector origin, direction;
            GetRay(_lastClick, out origin, out direction);
            double[] seen = info.Where(item => item.Name == "base").Select(item => item.Values).
                                 OrderBy(v => new Vector(v[4], v[5], v[6]).Dot(direction)).First();
            //
            CadModeEdit edit = new CadModeEdit(CadModeValue.Move, CadEditOperationEnum.Move, new Vector(seen[1], seen[2], seen[3]));
            edit.GeometryIds = first.GeometryIds;
            edit.KernelIds = first.KernelIds;
            edit.Selection = first.Selection;
            edit.PartName = first.PartName;
            edit.InputFileName = first.InputFileName;
            edit.HandleDirection = new Vector(seen[4], seen[5], seen[6]);
            BasePart part = GetPart(id);
            int faceId = Array.IndexOf(part.Visualization.FaceKernelIds, (int)seen[0]);
            edit.Face = faceId < 0 ? picked : new CadModeFace(_controller.Model.Geometry, part, faceId);
            edit.Axes = GetFreeAxes(edit.HandleDirection);
            double[] box = info.Where(item => item.Name == "box").Select(item => item.Values).FirstOrDefault();
            double radius = 0;
            if (box != null)
            {
                Vector side = new Vector(box);
                edit.Axes = CadModeEdit.GetAxes(edit.HandleDirection, side);
                bool isFirst = Math.Abs(edit.Axes[0].Dot(side)) > 0.5;
                edit.HalfSizes = isFirst ? new double[] { box[3], box[4] } : new double[] { box[4], box[3] };
                radius = Math.Max(box[3], box[4]);
            }
            // Its own edges move along
            Vector middle = edit.Position;
            Func<CadModeEdge, bool> isOwn = edge => edge.IsLine ?
                box != null && Enumerable.Range(0, 2).All(i => new Vector[] { edge.Start, edge.End }.
                    All(p => Math.Abs((p - middle).Dot(edit.Axes[i])) < edit.HalfSizes[i] * 1.001)) :
                edge.IsCircle && (edge.GetCenter() - middle).Length < 1E-3 * (1 + radius);
            edit.SetReferences(edit.Face.Edges.Where(edge => !isOwn(edge)), false);
            if (box == null && edit.References.Any(r => r.IsLine)) AlignToEdges(edit);
            Open(edit);
        }
        private static void AlignToEdges(CadModeEdit edit)
        {
            CadModeReference longest = edit.References.Where(r => r.IsLine).
                                            OrderByDescending(r => (r.Edge.End - r.Edge.Start).Length).First();
            edit.Axes = CadModeEdit.GetAxes(edit.HandleDirection, (longest.Edge.End - longest.Edge.Start).Normalized);
            edit.MeasureFromNearestEdges();
        }
        private static Vector[] GetFreeAxes(Vector normal)
        {
            Vector along = Math.Abs(normal.X) < 0.9 ? new Vector(1, 0, 0) : new Vector(0, 1, 0);
            return CadModeEdit.GetAxes(normal, (along - normal * along.Dot(normal)).Normalized);
        }
        private static double GetNiceValue(double value)
        {
            if (!(value > 0)) return 1;
            double decade = Math.Pow(10, Math.Floor(Math.Log10(value)));
            double digit = value / decade;
            return Math.Round(decade * (digit < 2 ? 1 : digit < 5 ? 2 : 5), 9);
        }

        // The open edit
        private void Open(CadModeEdit edit)
        {
            _edit = edit;
            _hovered = null;
            string[] names = new string[0];
            if (edit.Kind == CadModeValue.Distance || (edit.Kind == CadModeValue.EdgeSize && _tool == CadModeTool.Chamfer))
                names = new string[] { "Distance" };
            else if (edit.Kind == CadModeValue.Diameter) names = new string[] { "Diameter" };
            else if (edit.Kind == CadModeValue.Radius || edit.Kind == CadModeValue.EdgeSize) names = new string[] { "Radius" };
            else if (edit.Kind == CadModeValue.Box) names = new string[] { "Width", "Length", "Height" };
            else if (edit.Kind == CadModeValue.Cylinder) names = new string[] { "Diameter", "Height" };
            else if (edit.Kind == CadModeValue.MovePart) names = new string[] { "Move X", "Y", "Z", "Turn", "Copies" };
            else if (edit.Kind == CadModeValue.Align) names = new string[] { edit.AlignFace.IsRound ? "Shift" : "Gap" };
            else if (edit.Kind == CadModeValue.Clean) names = new string[] { "Holes up to diameter", "Fillets up to radius" };
            //
            _values.SuspendLayout();
            for (int i = 0; i < _fields.Length; i++)
            {
                _labels[i].Visible = _fields[i].Visible = i < names.Length;
                if (i < names.Length) _labels[i].Text = _fields[i].AccessibleName = names[i];
            }
            _unitLabel.Text = _controller.Model.UnitSystem.LengthUnitAbbreviation;
            _unitLabel.Visible = names.Length > 0;
            SetExtraButton();
            // A control that is shown for the first time takes its place in the row anew
            Control[] row = Enumerable.Range(0, _fields.Length).SelectMany(i => new Control[] { _labels[i], _fields[i] }).
                            Concat(new Control[] { _unitLabel, _extraButton, _okButton, _errorLabel }).ToArray();
            for (int i = 0; i < row.Length; i++) _values.Controls.SetChildIndex(row[i], i);
            _values.ResumeLayout();
            foreach (CadModeField field in _distances) field.Visible = edit.HasPosition;
            if (edit.HasPosition) ShowHint("Drag it or type the distances. Click another edge to measure from there. Enter applies.");
            //
            ShowValues();
            UpdateEdit();
            _values.Visible = true;
            PlaceOverlays();
            if (edit.HasPosition && names.Length == 0) _distances[0].Activate();
            else if (names.Length > 0) _fields[0].Activate();
        }
        // The values of the edit in the fields; the one being typed is left as it is typed
        private void ShowValues(CadModeField typed = null)
        {
            if (_edit.Kind == CadModeValue.MovePart) { ShowMoveValues(typed); return; }
            double[] values = new double[] { _edit.Value, _edit.Value2, _edit.Height };
            if (_edit.Kind == CadModeValue.Cylinder) values[1] = _edit.Height;
            for (int i = 0; i < 3; i++) if (_fields[i] != typed) _fields[i].SetValue(values[i]);
            if (!_edit.HasPosition) return;
            for (int i = 0; i < 2; i++) if (_distances[i] != typed) _distances[i].SetValue(_edit.GetDistance(i));
        }
        private void ValuesTyped()
        {
            if (_edit == null) return;
            _edit.IsTouched = true;
            //
            double?[] values = _fields.Select(field => field.Value).ToArray();
            int count = _fields.Count(field => field.Visible);
            if (values.Take(count).Any(value => !value.HasValue)) { ShowInvalid("Enter a number."); return; }
            // A box keeps its distances to the edges when its size changes
            double[] distances = _edit.HasPosition ? new double[] { _edit.GetDistance(0), _edit.GetDistance(1) } : null;
            if (_edit.Kind == CadModeValue.MovePart) { MoveValuesTyped(values); return; }
            ClearTarget();
            _edit.Value = values[0].Value;
            if (_edit.Kind == CadModeValue.Clean) { _edit.Value2 = values[1].Value; foreach (var item in _edit.SmallFeatures) item.IsToggled = false; }
            if (_edit.Kind == CadModeValue.Box) { _edit.Value2 = values[1].Value; _edit.Height = values[2].Value; }
            else if (_edit.Kind == CadModeValue.Cylinder) _edit.Height = values[1].Value;
            if (distances != null) for (int i = 0; i < 2; i++) _edit.SetDistance(i, distances[i]);
            UpdateEdit();
        }
        private void DistanceTyped(int axis)
        {
            if (_edit == null || !_edit.HasPosition) return;
            //
            double? value = _distances[axis].Value;
            if (!value.HasValue) { ShowInvalid("Enter a number."); return; }
            _edit.IsTouched = true;
            _edit.SetDistance(axis, value.Value);
            UpdateEdit();
        }
        private void ShowInvalid(string error)
        {
            _edit.Version++;
            _edit.PreviewVersion = _edit.Version;
            _edit.Lines = null;
            _edit.Error = error;
            ShowEditError();
            Draw();
        }
        private void ShowEditError()
        {
            string error = _edit == null || !_edit.IsPreviewCurrent ? null : _edit.Error;
            string text = error ?? (_edit == null ? null : _edit.Info);
            _errorLabel.ForeColor = error == null ? Color.FromArgb(70, 70, 70) : Color.FromArgb(179, 35, 26);
            _errorLabel.Text = text ?? "";
            _errorLabel.Visible = text != null;
        }
        private void CutThrough()
        {
            if (_edit == null) return;
            _edit.IsTouched = true;
            BoundingBox box = _controller.Model.Geometry.Parts[_edit.PartName].BoundingBox;
            _edit.Height = -Math.Ceiling(new Vector(box.GetXSize(), box.GetYSize(), box.GetZSize()).Length);
            ShowValues();
            UpdateEdit();
        }
        // A value was dragged or typed
        private void UpdateEdit()
        {
            _edit.Version++;
            _edit.Error = null;
            if (_edit.IsLocal)
            {
                _edit.PreviewVersion = _edit.Version;
                _edit.Error = _edit.GetLocalError();
                _edit.Lines = _edit.GetLocalLines();
                if (_edit.Kind == CadModeValue.Clean) _edit.Info = DescribeSmallFeatures();
            }
            else if (!_edit.IsChanged)
            {
                _edit.PreviewVersion = _edit.Version;
                _edit.Lines = null;
            }
            else
            {
                _edit.Error = _edit.GetCadEdit().CheckValidity();
                if (_edit.Error != null) { _edit.PreviewVersion = _edit.Version; _edit.Lines = null; }
                else RunPreview();
            }
            ShowEditError();
            Draw();
            PlaceOverlays();
        }
        // One preview runs at a time and the next one takes the values as they are then, so a drag never waits for it
        private async void RunPreview()
        {
            if (_previewRunning) return;
            _previewRunning = true;
            try
            {
                while (_edit != null && !_edit.IsPreviewCurrent)
                {
                    CadModeEdit edit = _edit;
                    int version = edit.Version;
                    CadEdit cadEdit = edit.GetCadEdit();
                    string error = null, report = null;
                    List<double[][]> lines = null;
                    try
                    {
                        lines = await Task.Run(() => Controller.PreviewCadEdit(cadEdit, edit.KernelIds, edit.InputFileName, out error,
                                                                                out report, edit.TargetFileName, edit.TargetKernelId));
                    }
                    catch (Exception ex) { error = ex.Message; }
                    //
                    if (_form.IsDisposed) return;
                    if (_edit != edit) continue;
                    edit.Lines = lines;
                    edit.Error = error;
                    if (edit.Kind == CadModeValue.Midsurface) edit.Info = report;
                    edit.PreviewVersion = version;
                    ShowEditError();
                    Draw();
                    PlaceOverlays();
                }
            }
            finally { _previewRunning = false; }
        }
        // Applies the open edit; false when it cannot be made, which leaves it open. Leaving an edit - with a click beside it,
        // another tool or Done - applies only what the user has set, and takes a value that was only suggested back
        private bool Commit(bool isConfirmed = false)
        {
            if (_edit == null) return true;
            if (_drag != DragEnum.None) return false;
            //
            CadModeEdit edit = _edit;
            if (!isConfirmed && !edit.IsTouched) { CancelEdit(); return true; }
            if (edit.IsPreviewCurrent && edit.Error != null) return false;
            if (!edit.IsChanged) { CancelEdit(); return true; }
            //
            string told = null;
            try
            {
                if (edit.IsLocal || edit.Kind == CadModeValue.Midsurface) told = ApplyParts(edit);
                else Apply(edit.GetCadEdit(), edit);
            }
            catch (CaeException ex)
            {
                edit.Error = ex.Message;
                edit.PreviewVersion = edit.Version;
                ShowEditError();
                PlaceOverlays();
                return false;
            }
            CancelEdit();
            if (told != null) ShowHint(told);
            return true;
        }
        // The kernel is asked first, so an edit it refuses never reaches the history
        private void Apply(CadEdit cadEdit, CadModeEdit edit)
        {
            string inputFileName = edit == null ? null : edit.InputFileName;
            _applying = true;
            _form.Cursor = Cursors.WaitCursor;
            try
            {
                if (edit == null || !edit.IsPreviewCurrent)
                {
                    if (inputFileName == null) inputFileName = _controller.WriteCadEditInput(GetPart(cadEdit.CreationIds[0]).Name);
                    int[] kernelIds = edit == null ? _controller.GetCadEditKernelIds(cadEdit.CreationIds) : edit.KernelIds;
                    string error, report;
                    Controller.PreviewCadEdit(cadEdit, kernelIds, inputFileName, out error, out report,
                                              edit == null ? null : edit.TargetFileName, edit == null ? -1 : edit.TargetKernelId);
                    if (error != null) throw new CaeException(error);
                }
                bool stateSet = _form.SetStateWorking("CAD edit...");
                _controller.BeginCadEditStep(GetLabel(edit, cadEdit));
                try { _controller.CadEditCommand(cadEdit); }
                finally { _controller.EndCadEditStep(); if (stateSet) _form.SetStateReady("CAD edit..."); }
            }
            finally
            {
                if (edit == null && inputFileName != null) System.IO.File.Delete(inputFileName);
                _form.Cursor = Cursors.Default;
                _applying = false;
            }
        }
        // Takes the edit off the screen, but leaves what is picked
        private void CloseEdit()
        {
            EndDrag();
            _picksTarget = false;
            if (_edit == null) return;
            //
            _edit.DeleteInputFile();
            _edit = null;
            _hovered = null;
            _values.Visible = false;
            foreach (CadModeField field in _distances) field.Visible = false;
        }
        private void CancelEdit()
        {
            CloseEdit();
            _alignFace = null;
            _pickedPartNames = new string[0];
            _controller.ClearAllSelection();
            ShowHint();
            _vtk.Focus();
        }
        private void Undo()
        {
            if (_isInDialog) return;
            if (_edit != null) { CancelEdit(); return; }
            if (_controller.CanUndoCadEdit) GoToChange(_numOfDoneChanges - 1);
        }

        // Keyboard
        public bool ProcessKey(Keys keyData)
        {
            if (!_active || _isInDialog || !IsKeyForMode()) return false;
            //
            if (keyData == Keys.Escape)
            {
                if (_picksTarget) RunSafe(EndTargetPick);
                else if (_edit != null || _alignFace != null || _controller.Selection.Nodes.Count > 0) RunSafe(CancelEdit);
                else RunSafe(Exit);
                return true;
            }
            if (keyData == Keys.Enter)
            {
                if (_edit == null && _tool == CadModeTool.Fill) RunSafe(FillPicked);
                else if (_edit == null && GetTool(_tool).Kind == CadModeToolKind.Parts) RunSafe(RunPartsTool);
                else RunSafe(() => Commit(true));
                return true;
            }
            if (keyData == (Keys.Control | Keys.Z)) { RunSafe(Undo); return true; }
            if (keyData == (Keys.Control | Keys.Y)) { RunSafe(() => { if (_edit == null) GoToChange(_numOfDoneChanges + 1); }); return true; }
            if (keyData == Keys.Delete && _edit == null)
            {
                if (_tool == CadModeTool.Delete) RunSafe(RunPartsTool);
                else if (!IsPickingParts) RunSafe(FillPicked);
                return true;
            }
            if (keyData == Keys.U && _edit != null && _edit.Kind == CadModeValue.Distance) { RunSafe(ExtraClicked); return true; }
            if ((keyData == Keys.Tab || keyData == (Keys.Tab | Keys.Shift)) && _edit != null)
            {
                CadModeField[] fields = _fields.Concat(_distances).Where(field => field.Visible).ToArray();
                int index = Array.FindIndex(fields, field => field.Focused);
                index += keyData == Keys.Tab ? 1 : -1;
                fields[(index + fields.Length) % fields.Length].Activate();
                return true;
            }
            // The fields take numbers only, so a letter is a tool in them as well
            foreach (var item in _tools)
            {
                if (item.Key != Keys.None && keyData == item.Key) { RunSafe(() => SetTool(item.Tool)); return true; }
            }
            // The keys of the model tree, such as the space that hides a part, wait until the mode is left
            return keyData == Keys.Space || keyData == Keys.Delete && _edit == null;
        }
        private bool IsKeyForMode()
        {
            Control focused = Control.FromChildHandle(GetFocus());
            if (focused == null || focused == _form) return true;
            for (Control control = focused; control != null; control = control.Parent)
                if (control == _vtk || _overlays.Contains(control)) return true;
            return false;
        }

        // Mouse
        private Point _lastClick;
        public bool PreFilterMessage(ref Message m)
        {
            if (!_active || _applying || _isInDialog || View == null || m.HWnd != _vtk.NativeHost.ViewWindow) return false;
            if (m.Msg != WM_MOUSEMOVE && m.Msg != WM_LBUTTONDOWN && m.Msg != WM_LBUTTONUP && m.Msg != WM_LBUTTONDBLCLK) return false;
            //
            long position = m.LParam.ToInt64();
            Point mouse = new Point((short)(position & 0xFFFF), (short)((position >> 16) & 0xFFFF));
            int buttons = (int)m.WParam.ToInt64();
            bool handled = false;
            int message = m.Msg;
            IntPtr wParam = m.WParam, lParam = m.LParam;
            RunSafe(() => handled = HandleMouse(message, mouse, buttons, wParam, lParam));
            return handled;
        }
        private bool HandleMouse(int message, Point mouse, int buttons, IntPtr wParam, IntPtr lParam)
        {
            if (message == WM_LBUTTONDOWN || message == WM_LBUTTONDBLCLK) return MouseDown(mouse, buttons, lParam);
            if (message == WM_LBUTTONUP)
            {
                if (_drag == DragEnum.None) return false;
                EndDrag();
                return true;
            }
            // Moves
            if (_drag == DragEnum.None)
            {
                // The view shows what a click would pick
                if (_picksTarget || _edit != null && _edit.Kind == CadModeValue.Clean) return false;
                if (_edit == null || (buttons & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON)) != 0) return false;
                CadModeReference hovered = _edit.HasPosition && !IsOnGrip(mouse) ? GetReference(mouse) : null;
                if (hovered != _hovered) { _hovered = hovered; Draw(); }
                Cursor.Current = hovered != null ? Cursors.Hand : CanDrag(mouse) ? Cursors.SizeAll : Cursors.Default;
                // The view would highlight what a click could pick, but the click belongs to the edit
                return true;
            }
            // A redraw of the view sends moves of its own, which do not carry the button
            if ((buttons & MK_LBUTTON) == 0 || _edit == null) return true;
            if (_drag == DragEnum.Arrow) DragArrow(mouse);
            else if (_drag == DragEnum.Body) DragBody(mouse);
            else if (_drag == DragEnum.Axis) DragAxis(mouse);
            else if (_drag == DragEnum.Ring) DragRing(mouse);
            return true;
        }
        private bool MouseDown(Point mouse, int buttons, IntPtr lParam)
        {
            _lastClick = mouse;
            if (_edit == null || _picksTarget || _edit.Kind == CadModeValue.Clean) return false;
            //
            bool isAdding = (buttons & (MK_SHIFT | MK_CONTROL)) != 0;
            if (isAdding && (_edit.Kind == CadModeValue.Distance || _edit.Kind == CadModeValue.EdgeSize ||
                             _edit.Kind == CadModeValue.MovePart)) return false;
            //
            CadModeReference reference = null;
            int axisIndex;
            DragEnum partDrag = _edit.Kind == CadModeValue.MovePart ? GetPartHandle(mouse, out axisIndex) : GetNoHandle(out axisIndex);
            if (partDrag != DragEnum.None) StartPartDrag(partDrag, axisIndex, mouse);
            else if (_edit.HasArrow && IsOnArrow(mouse)) StartDrag(DragEnum.Arrow, mouse);
            else if (_edit.HasPosition && IsOnGrip(mouse)) StartDrag(DragEnum.Body, mouse);
            else if (_edit.HasPosition && (reference = GetReference(mouse)) != null)
            {
                int axis = _edit.MeasureFrom(reference);
                _hovered = null;
                StartDrag(DragEnum.Swallow, mouse);
                ShowValues();
                UpdateEdit();
                _distances[axis].Activate();
            }
            else if (_edit.HasPosition && IsOnBody(mouse)) StartDrag(DragEnum.Body, mouse);
            else if (_edit.HasArrow && !_edit.HasPosition && IsOnFace(mouse)) StartDrag(DragEnum.Arrow, mouse);
            else
            {
                // A click beside the edit applies it and then picks what it was made on
                StartDrag(DragEnum.Swallow, mouse);
                IntPtr window = _vtk.NativeHost.ViewWindow;
                _form.BeginInvoke((Action)(() => RunSafe(() =>
                {
                    EndDrag();
                    if (!Commit()) return;
                    PostMessage(window, WM_LBUTTONDOWN, (IntPtr)MK_LBUTTON, lParam);
                    PostMessage(window, WM_LBUTTONUP, IntPtr.Zero, lParam);
                })));
            }
            return true;
        }
        private bool CanDrag(Point mouse)
        {
            if (_edit.Kind == CadModeValue.MovePart) return GetPartHandle(mouse, out _) != DragEnum.None;
            if (_edit.HasArrow && IsOnArrow(mouse)) return true;
            return _edit.HasPosition ? IsOnGrip(mouse) || IsOnBody(mouse) : IsOnFace(mouse);
        }
        private void StartDrag(DragEnum drag, Point mouse)
        {
            _drag = drag;
            _dragStart = mouse;
            _dragValue = _edit.ArrowValue;
            _dragPosition = _edit.Position;
            // The release reaches the view also when the mouse has left it
            SetCapture(_vtk.NativeHost.ViewWindow);
        }
        private void EndDrag()
        {
            if (_drag == DragEnum.None) return;
            _drag = DragEnum.None;
            ReleaseCapture();
        }
        private void DragArrow(Point mouse)
        {
            double distance;
            if (!GetWayAlong(GetArrowStart(), _edit.HandleDirection, mouse, out distance)) return;
            double step = GetStep();
            double value = Math.Round((_dragValue + _edit.ArrowFactor * distance) / step) * step;
            if (_edit.Kind == CadModeValue.EdgeSize || _edit.Kind == CadModeValue.Radius || _edit.Kind == CadModeValue.Diameter)
                value = Math.Max(value, step);
            // A body without a height is neither added nor cut
            if (value == 0 && _edit.HasPosition) return;
            value = Math.Round(value, 9);
            if (value == _edit.ArrowValue && _edit.TargetIds == null) return;
            ClearTarget();
            _edit.IsTouched = true;
            _edit.ArrowValue = value;
            ShowValues();
            UpdateEdit();
        }
        // The way of the drag along a direction of the model; false when it is seen from its end and has none on the screen
        private bool GetWayAlong(Vector origin, Vector direction, Point mouse, out double distance)
        {
            PointF start = ToView(origin), end = ToView(origin + direction * (100 * GetPixelSize()));
            double dx = end.X - start.X, dy = end.Y - start.Y, square = dx * dx + dy * dy;
            distance = square < 100 ? 0 :
                       ((mouse.X - _dragStart.X) * dx + (mouse.Y - _dragStart.Y) * dy) / square * 100 * GetPixelSize();
            return square >= 100;
        }
        private void DragBody(Point mouse)
        {
            Vector from, to;
            if (!GetPointOnPlane(_dragStart, out from) || !GetPointOnPlane(mouse, out to)) return;
            //
            double step = GetStep();
            Vector before = _edit.Position;
            _edit.Position = _dragPosition + (to - from);
            for (int i = 0; i < 2; i++)
            {
                _edit.UpdateSide(i);
                double distance = _edit.GetDistance(i);
                // An edge near another one snaps to it
                bool isFlush = _edit.GetHalf(i) > 0 && Math.Abs(distance) < 8 * GetPixelSize();
                _edit.SetDistance(i, isFlush ? 0 : Math.Round(Math.Round(distance / step) * step, 9));
            }
            if ((_edit.Position - before).Length < 1E-9) return;
            _edit.IsTouched = true;
            ShowValues();
            UpdateEdit();
        }

        // View
        private PointF ToView(Vector point)
        {
            // The view counts its pixels from the bottom
            double[] display = View.WorldToDisplay(point.ToArray());
            return new PointF((float)display[0], (float)(_vtk.NativeHost.ClientSize.Height - 1 - display[1]));
        }
        // The view is parallel, so a pixel has the same size everywhere
        private double GetPixelSize()
        {
            return (new Vector(View.DisplayToWorld(new double[] { 100, 0 })) - new Vector(View.DisplayToWorld(new double[] { 0, 0 }))).
                   Length / 100;
        }
        // Steps of 1, 2 or 5 that a few pixels of the mouse make
        private double GetStep()
        {
            return GetNiceValue(4 * GetPixelSize());
        }
        private void GetRay(Point mouse, out Vector origin, out Vector direction)
        {
            direction = new Vector(_vtk.GetViewPlaneNormal()).Normalized * -1;
            origin = new Vector(View.DisplayToWorld(new double[] { mouse.X, _vtk.NativeHost.ClientSize.Height - 1 - mouse.Y }));
        }
        private bool GetPointOnPlane(Point mouse, out Vector point)
        {
            Vector origin, direction;
            GetRay(mouse, out origin, out direction);
            double slope = direction.Dot(_edit.HandleDirection);
            point = origin;
            if (Math.Abs(slope) < 0.05) return false;
            point = origin + direction * ((_edit.Position - origin).Dot(_edit.HandleDirection) / slope);
            return true;
        }
        private static double GetDistance(PointF a, PointF b, Point mouse)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, square = dx * dx + dy * dy;
            double t = square == 0 ? 0 : Math.Max(0, Math.Min(1, ((mouse.X - a.X) * dx + (mouse.Y - a.Y) * dy) / square));
            double x = a.X + t * dx - mouse.X, y = a.Y + t * dy - mouse.Y;
            return Math.Sqrt(x * x + y * y);
        }
        // The arrow of a body stands on it, but on the face for a cut, and always clear of the handle that moves it
        private Vector GetArrowStart()
        {
            if (!_edit.HasPosition) return _edit.ArrowStart;
            return _edit.Position + _edit.HandleDirection * Math.Max(_edit.Height, (GripPixels + 9) * GetPixelSize());
        }
        private bool IsOnArrow(Point mouse)
        {
            Vector start = GetArrowStart();
            return GetDistance(ToView(start), ToView(start + _edit.HandleDirection * (ArrowPixels * GetPixelSize())), mouse) < 10;
        }
        private bool IsOnGrip(Point mouse)
        {
            PointF grip = ToView(_edit.Position);
            return GetDistance(grip, grip, mouse) <= GripPixels + 2;
        }
        private bool IsOnBody(Point mouse)
        {
            Vector point;
            if (!GetPointOnPlane(mouse, out point)) return false;
            Vector offset = point - _edit.Position;
            if (_edit.Kind == CadModeValue.Cylinder) return offset.Length < _edit.Value / 2;
            double[] half = _edit.Kind == CadModeValue.Box ? new double[] { _edit.Value / 2, _edit.Value2 / 2 } : _edit.HalfSizes;
            return Enumerable.Range(0, 2).All(i => Math.Abs(offset.Dot(_edit.Axes[i])) < half[i]);
        }
        private bool IsOnFace(Point mouse)
        {
            if (_edit.Face == null) return false;
            Vector origin, direction;
            GetRay(mouse, out origin, out direction);
            return direction.Dot(_edit.Face.Normal) < 0 && !double.IsInfinity(_edit.Face.Intersect(origin, direction));
        }
        private CadModeReference GetReference(Point mouse)
        {
            CadModeReference best = null;
            double bestDistance = 9;
            foreach (CadModeReference reference in _edit.References)
            {
                if (reference.Edge == null || !_edit.CanMeasureFrom(reference)) continue;
                foreach (Vector[] segment in reference.Edge.Segments)
                {
                    double distance = GetDistance(ToView(segment[0]), ToView(segment[1]), mouse);
                    if (distance >= bestDistance) continue;
                    bestDistance = distance;
                    best = reference;
                }
            }
            return best;
        }

        // Drawing
        private static double[][] Line(Vector a, Vector b)
        {
            return new double[][] { a.ToArray(), b.ToArray() };
        }
        private void Draw()
        {
            if (_edit == null || _applying) return;
            //
            double pixel = GetPixelSize();
            List<double[][]> handles = new List<double[][]>();
            List<double[][]> dimensions = new List<double[][]>();
            List<double[][]> references = new List<double[][]>();
            List<double[][]> hovered = new List<double[][]>();
            if (_edit.HasArrow) AddArrow(handles, GetArrowStart(), _edit.HandleDirection, ArrowPixels * pixel, 0.22);
            if (_edit.HasPosition)
            {
                AddGrip(handles, pixel);
                for (int i = 0; i < 2; i++)
                {
                    Vector side = GetMeasuredSide(i), across = _edit.Axes[i] * _edit.Sides[i];
                    Vector edge = side - across * _edit.GetDistance(i);
                    if ((side - edge).Length > 2 * pixel)
                    {
                        dimensions.Add(Line(side, edge));
                        AddHead(dimensions, edge, (edge - side).Normalized, 9 * pixel);
                    }
                    dimensions.Add(Line(edge, edge - across * (34 * pixel)));
                    AddEdge(references, _edit.Measured[i]);
                }
                AddEdge(hovered, _hovered);
            }
            if (_edit.Kind == CadModeValue.MovePart || _edit.Kind == CadModeValue.Clean || _edit.Kind == CadModeValue.Align)
            {
                DrawParts(pixel);
                return;
            }
            _controller.DrawCadEditLines((_edit.IsPreviewCurrent ? _edit.Lines : GetQuickLines(), _handleColor, 2),
                                         (references, _dimensionColor, 4), (hovered, _hoverColor, 5),
                                         (dimensions, _dimensionColor, 2), (handles, _handleColor, 4));
        }
        private Vector GetMeasuredSide(int axis)
        {
            return _edit.Position - _edit.Axes[axis] * (_edit.Sides[axis] * _edit.GetHalf(axis));
        }
        private static void AddEdge(List<double[][]> lines, CadModeReference reference)
        {
            if (reference != null && reference.Edge != null)
                foreach (Vector[] segment in reference.Edge.Segments) lines.Add(Line(segment[0], segment[1]));
        }
        private void AddHead(List<double[][]> lines, Vector tip, Vector direction, double size)
        {
            // The head lies in the plane of the screen
            Vector side = direction.Cross(new Vector(_vtk.GetViewPlaneNormal())).Normalized * (0.45 * size);
            lines.Add(Line(tip, tip - direction * size + side));
            lines.Add(Line(tip, tip - direction * size - side));
        }
        private void AddArrow(List<double[][]> lines, Vector start, Vector direction, double length, double head)
        {
            Vector tip = start + direction * length;
            lines.Add(Line(start, tip));
            AddHead(lines, tip, direction, head * length);
        }
        private void AddGrip(List<double[][]> lines, double pixel)
        {
            Vector normal = new Vector(_vtk.GetViewPlaneNormal()).Normalized;
            Vector up = Math.Abs(normal.Y) < 0.9 ? new Vector(0, 1, 0) : new Vector(1, 0, 0);
            Vector right = up.Cross(normal).Normalized * (GripPixels * pixel);
            up = normal.Cross(right);
            Func<int, Vector> onCircle = i => _edit.Position + right * Math.Cos(i * Math.PI / 12) + up * Math.Sin(i * Math.PI / 12);
            for (int i = 0; i < 24; i++) lines.Add(Line(onCircle(i), onCircle(i + 1)));
            lines.Add(Line(_edit.Position - right * 0.6, _edit.Position + right * 0.6));
            lines.Add(Line(_edit.Position - up * 0.6, _edit.Position + up * 0.6));
        }
        // What the edit will look like, until the kernel has answered
        private List<double[][]> GetQuickLines()
        {
            List<double[][]> lines = new List<double[][]>();
            if (_edit.Kind == CadModeValue.Distance && _edit.Face != null && _edit.Face.IsPlane)
            {
                Vector move = _edit.HandleDirection * _edit.Value;
                foreach (Vector[] segment in _edit.Face.Edges.SelectMany(edge => edge.Segments))
                    lines.Add(Line(segment[0] + move, segment[1] + move));
            }
            else if (_edit.Kind == CadModeValue.Box || _edit.Kind == CadModeValue.Cylinder)
            {
                bool isBox = _edit.Kind == CadModeValue.Box;
                Vector u = _edit.Axes[0] * (_edit.Value / 2), v = _edit.Axes[1] * ((isBox ? _edit.Value2 : _edit.Value) / 2);
                Vector top = _edit.HandleDirection * _edit.Height;
                int count = isBox ? 4 : 32;
                Func<int, Vector> corner = i => _edit.Position + (isBox ? u * (i % 4 == 0 || i % 4 == 3 ? 1 : -1) + v * (i % 4 < 2 ? 1 : -1) :
                                                                  u * Math.Cos(i * Math.PI / 16) + v * Math.Sin(i * Math.PI / 16));
                for (int i = 0; i < count; i++)
                {
                    lines.Add(Line(corner(i), corner(i + 1)));
                    lines.Add(Line(corner(i) + top, corner(i + 1) + top));
                    if (isBox || i % 8 == 0) lines.Add(Line(corner(i), corner(i) + top));
                }
            }
            // The last answer of the kernel is nearer than nothing
            else if (_edit.Lines != null) return _edit.Lines;
            return lines;
        }

        // Layout
        private void PlaceEnterPanel()
        {
            Point location = new Point(_vtk.Right - _enterPanel.Width - 12, _vtk.Top + 12);
            if (_enterPanel.Location != location) _enterPanel.Location = location;
        }
        private void PlaceOverlays()
        {
            if (!_active || View == null) return;
            //
            Size barSize = new Size(Math.Max(200, _vtk.Width - 8), 0);
            if (_bar.MaximumSize != barSize) _bar.MaximumSize = barSize;
            _bar.Location = new Point(_vtk.Left + Math.Max(4, (_vtk.Width - _bar.Width) / 2), _vtk.Top + 10);
            _hintLabel.MaximumSize = new Size(Math.Max(100, _vtk.Width - 40), 0);
            _hintPanel.Location = new Point(_vtk.Left + Math.Max(4, (_vtk.Width - _hintPanel.Width) / 2), _bar.Bottom + 6);
            PlaceChanges();
            if (_edit == null) return;
            //
            double pixel = GetPixelSize();
            Rectangle area = Rectangle.FromLTRB(_vtk.Left + 6, _hintPanel.Bottom + 6, _vtk.Right - 6, _vtk.Bottom - 6);
            if (_edit.Kind == CadModeValue.Clean || _edit.Kind == CadModeValue.Midsurface)
            {
                Place(_values, new PointF((_vtk.Width - _values.Width) / 2f, area.Top - _vtk.Top), area, GetTaken());
                return;
            }
            if (_edit.Kind == CadModeValue.MovePart || _edit.Kind == CadModeValue.Align)
            {
                PointF handle = ToView(GetPartAnchor());
                Place(_values, new PointF(handle.X - _values.Width / 2f, handle.Y + (float)ArrowPixels + 24), area, GetTaken());
                return;
            }
            Vector tip = _edit.HasArrow ? GetArrowStart() + _edit.HandleDirection * (ArrowPixels * pixel) : _edit.Position;
            PointF anchor = ToView(tip);
            if (_edit.HasPosition)
            {
                PointF grip = ToView(_edit.Position);
                anchor = new PointF(Math.Max(anchor.X, grip.X + 30), _edit.HasArrow ? anchor.Y : grip.Y - 60);
            }
            List<Rectangle> taken = GetTaken();
            if (_edit.HasPosition)
            {
                for (int i = 0; i < 2; i++)
                {
                    Vector end = GetMeasuredSide(i) - _edit.Axes[i] * (_edit.Sides[i] * (_edit.GetDistance(i) + 34 * pixel));
                    PointF p = ToView(end), from = ToView(GetMeasuredSide(i));
                    // The field stands behind the end of its line
                    float dx = p.X - from.X, dy = p.Y - from.Y, length = Math.Max(1, (float)Math.Sqrt(dx * dx + dy * dy));
                    Size size = _distances[i].Size;
                    PointF center = new PointF(p.X + dx / length * size.Width / 2, p.Y + dy / length * size.Height / 2);
                    taken.Add(Place(_distances[i], new PointF(center.X - size.Width / 2f, center.Y - size.Height / 2f), area, taken));
                }
            }
            Place(_values, new PointF(anchor.X + 18, anchor.Y - _values.Height / 2f), area, taken);
        }
        // Places a control in the view, moved down past those that are placed already
        private Rectangle Place(Control control, PointF location, Rectangle area, List<Rectangle> taken)
        {
            Point p = new Point(_vtk.Left + (int)location.X, _vtk.Top + (int)location.Y);
            Rectangle rectangle = new Rectangle(p, control.Size);
            Action keepInside = () =>
            {
                rectangle.X = Math.Max(area.Left, Math.Min(area.Right - rectangle.Width, rectangle.X));
                rectangle.Y = Math.Max(area.Top, Math.Min(area.Bottom - rectangle.Height, rectangle.Y));
            };
            keepInside();
            foreach (Rectangle other in taken)
            {
                if (!rectangle.IntersectsWith(other)) continue;
                rectangle.Y = other.Bottom + 4;
                if (rectangle.Bottom > area.Bottom) rectangle.Y = other.Top - rectangle.Height - 4;
                keepInside();
            }
            if (control.Bounds != rectangle) control.Location = rectangle.Location;
            return rectangle;
        }
    }
}
