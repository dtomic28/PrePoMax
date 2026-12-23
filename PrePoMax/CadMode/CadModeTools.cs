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
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrePoMax.CadMode
{
    // The tools of the bar, those that work on whole parts, the clean up and the dialogs of the application the bar opens
    partial class CadModeController
    {
        // Variables
        private double RingPixels { get { return 58 * _scale; } }
        private static readonly Color[] _axisColors = new Color[]
        {
            Color.FromArgb(206, 45, 45), Color.FromArgb(38, 145, 60), Color.FromArgb(38, 92, 214)
        };
        private static readonly (CadModeTool Tool, CadModeGroup Group, CadModeToolKind Kind, string Name, Keys Key, string Hint)[] _tools =
            new (CadModeTool, CadModeGroup, CadModeToolKind, string, Keys, string)[]
        {
            // Select stays in the bar with every group
            (CadModeTool.Select, CadModeGroup.Shape, CadModeToolKind.Edit, "Select", Keys.S, "Click a face to see what it is. Press Delete to remove a hole, a fillet or a body."),
            (CadModeTool.Pull, CadModeGroup.Shape, CadModeToolKind.Edit, "Pull", Keys.P, "Click a face, then drag it or type a value. A sharp edge gives a fillet."),
            (CadModeTool.Move, CadModeGroup.Shape, CadModeToolKind.Edit, "Move", Keys.M, "Click a hole or a body that stands free on a flat face, then drag it or type its distances."),
            (CadModeTool.Fill, CadModeGroup.Shape, CadModeToolKind.Edit, "Fill", Keys.F, "Click a hole, a fillet or a body to remove it. Hold Shift to pick more faces first, then press Enter."),
            (CadModeTool.Fillet, CadModeGroup.Shape, CadModeToolKind.Edit, "Fillet", Keys.R, "Click a sharp edge, then drag or type a radius. Hold Shift to pick more edges."),
            (CadModeTool.Chamfer, CadModeGroup.Shape, CadModeToolKind.Edit, "Chamfer", Keys.C, "Click a sharp edge, then drag or type a distance. Hold Shift to pick more edges."),
            (CadModeTool.Box, CadModeGroup.Shape, CadModeToolKind.Edit, "Box", Keys.B, "Click a flat face. Drag the arrow out to add a box or in to cut one."),
            (CadModeTool.Cylinder, CadModeGroup.Shape, CadModeToolKind.Edit, "Cylinder", Keys.Y, "Click a flat face. Drag the arrow out to add a cylinder or in to cut a hole."),
            (CadModeTool.Offset, CadModeGroup.Shape, CadModeToolKind.Dialog, "Offset", Keys.None, "Copy faces as new surfaces at a distance."),
            //
            (CadModeTool.MovePart, CadModeGroup.Parts, CadModeToolKind.Edit, "Move part", Keys.T, "Click a part, then drag an arrow to move it or a ring to turn it. Hold Shift to pick more parts."),
            (CadModeTool.Align, CadModeGroup.Parts, CadModeToolKind.Edit, "Align", Keys.A, "Click a face of the part that should move: a flat face, or a hole or a shaft."),
            (CadModeTool.Mirror, CadModeGroup.Parts, CadModeToolKind.Parts, "Mirror", Keys.None, "Click the part to mirror. Hold Shift to pick more, then press Enter."),
            (CadModeTool.Scale, CadModeGroup.Parts, CadModeToolKind.Parts, "Scale", Keys.None, "Click the part to scale. Hold Shift to pick more, then press Enter."),
            (CadModeTool.Split, CadModeGroup.Parts, CadModeToolKind.Dialog, "Split", Keys.None, "Cut a solid into pieces."),
            (CadModeTool.Join, CadModeGroup.Parts, CadModeToolKind.Parts, "Join", Keys.J, "Click the parts to join into one solid, then press Enter. They have to touch."),
            (CadModeTool.Compound, CadModeGroup.Parts, CadModeToolKind.Parts, "Compound", Keys.None, "Click the parts of the compound, then press Enter. Their meshes will be connected."),
            (CadModeTool.Hide, CadModeGroup.Parts, CadModeToolKind.Parts, "Hide", Keys.H, "Click the part to hide. Hold Shift to pick more, then press Enter."),
            (CadModeTool.ShowAll, CadModeGroup.Parts, CadModeToolKind.Dialog, "Show all", Keys.None, "Show all hidden parts."),
            (CadModeTool.Delete, CadModeGroup.Parts, CadModeToolKind.Parts, "Delete", Keys.None, "Click the part to delete, then press Enter. Hold Shift to pick more."),
            //
            (CadModeTool.Clean, CadModeGroup.Prepare, CadModeToolKind.Edit, "Clean up", Keys.K, "Set how large a hole or a fillet may be to be removed. Click one to take it in or leave it out. Enter removes them."),
            (CadModeTool.Midsurface, CadModeGroup.Prepare, CadModeToolKind.Edit, "Midsurface", Keys.None, "Click a thin solid to turn it into a surface in its middle."),
            (CadModeTool.Repair, CadModeGroup.Prepare, CadModeToolKind.Dialog, "Repair", Keys.None, "Repair the geometry of a part."),
            (CadModeTool.Check, CadModeGroup.Prepare, CadModeToolKind.Parts, "Check", Keys.None, "Click the part to look for short edges and small faces in."),
            (CadModeTool.SplitFace, CadModeGroup.Prepare, CadModeToolKind.Dialog, "Split face", Keys.None, "Divide a face, for example to put a load on a part of it."),
            (CadModeTool.MergeFaces, CadModeGroup.Prepare, CadModeToolKind.Dialog, "Merge faces", Keys.None, "Make one face of several."),
            (CadModeTool.DeleteFaces, CadModeGroup.Prepare, CadModeToolKind.Dialog, "Delete face", Keys.None, "Delete faces and leave the gap open."),
            (CadModeTool.FlipFace, CadModeGroup.Prepare, CadModeToolKind.Dialog, "Flip face", Keys.None, "Turn the front of a surface to the other side."),
            (CadModeTool.ToShell, CadModeGroup.Prepare, CadModeToolKind.Parts, "To shell", Keys.None, "Click the solid to make a surface of its outside from."),
            (CadModeTool.ToSolid, CadModeGroup.Prepare, CadModeToolKind.Parts, "To solid", Keys.None, "Click the closed surface to make a solid from.")
        };
        private CadModeGroup _group;
        private bool _isInDialog;
        private bool _picksTarget;
        private CadModeAlignFace _alignFace;
        private string[] _pickedPartNames = new string[0];
        private int _scan;
        private double _dragAngle;
        private int _dragAxis;


        // Properties
        private bool IsPickingParts
        {
            get
            {
                return GetTool(_tool).Kind == CadModeToolKind.Parts || _tool == CadModeTool.MovePart || _tool == CadModeTool.Midsurface;
            }
        }


        // Tools
        private static (CadModeTool Tool, CadModeGroup Group, CadModeToolKind Kind, string Name, Keys Key, string Hint) GetTool(CadModeTool tool)
        {
            return _tools.First(item => item.Tool == tool);
        }
        private void SetGroup(CadModeGroup group)
        {
            _group = group;
            _bar.SuspendLayout();
            foreach (var entry in _groupButtons) entry.Value.Checked = entry.Key == group;
            foreach (var item in _tools)
                _toolButtons[item.Tool].Visible = item.Tool == CadModeTool.Select || item.Group == group;
            _bar.ResumeLayout();
            if (_tool != CadModeTool.Select && GetTool(_tool).Group != group)
                SetTool(group == CadModeGroup.Parts ? CadModeTool.MovePart : CadModeTool.Select);
            PlaceOverlays();
        }
        private void SetTool(CadModeTool tool)
        {
            if (_isInDialog || !Commit()) return;
            //
            var item = GetTool(tool);
            if (item.Kind == CadModeToolKind.Dialog) { RunDialogTool(tool, null); return; }
            if (tool != CadModeTool.Select && item.Group != _group) SetGroup(item.Group);
            _tool = tool;
            _alignFace = null;
            _pickedPartNames = new string[0];
            _scan++;
            foreach (var entry in _toolButtons) entry.Value.Checked = entry.Key == tool;
            _controller.ClearAllSelection();
            SetPicking();
            ShowHint();
            if (tool == CadModeTool.Clean) FindSmallFeatures();
        }
        // The tools the faces and edges are not for; true when the pick was taken
        private bool HandleToolPick(int[] ids)
        {
            if (_picksTarget) { TargetPicked(ids); return true; }
            if (_edit != null && _edit.Kind == CadModeValue.Clean) { ToggleSmallFeature(ids); return true; }
            if (IsPickingParts) { PartsPicked(GetPickedPartNames(ids)); return true; }
            if (_tool == CadModeTool.Align) { AlignFacePicked(ids); return true; }
            return false;
        }
        private string[] GetPickedPartNames(int[] ids)
        {
            return ids.Select(id => _controller.GetTopGeometryPartName(GetPart(id).Name)).Distinct().ToArray();
        }
        private void PartsPicked(string[] partNames)
        {
            bool isAdding = (Control.ModifierKeys & Keys.Shift) == Keys.Shift;
            if (_tool == CadModeTool.MovePart) { StartMovePart(partNames, isAdding ? _edit : null); return; }
            CloseEdit();
            if (_tool == CadModeTool.Midsurface) { StartMidsurface(partNames[partNames.Length - 1]); return; }
            //
            if (NeedsMoreParts)
            {
                // Every click adds a part, or takes one off that is picked already
                if (!isAdding)
                    partNames = _pickedPartNames.Except(partNames).Concat(partNames.Except(_pickedPartNames)).ToArray();
                _pickedPartNames = partNames;
                SelectParts(partNames);
                if (partNames.Length == 0) ShowHint();
                else if (partNames.Length == 1) ShowHint(partNames[0] + ". Click the next one.");
                else ShowHint(partNames.Length + " parts. Click more, or press Enter.", false, GetTool(_tool).Name);
            }
            else if (isAdding || _tool == CadModeTool.Delete)
                ShowHint((partNames.Length == 1 ? partNames[0] : partNames.Length + " parts") + ". Press Enter.", false,
                         GetTool(_tool).Name);
            else RunPartsTool();
        }
        private bool NeedsMoreParts { get { return _tool == CadModeTool.Join || _tool == CadModeTool.Compound; } }
        private void SelectParts(string[] partNames)
        {
            var parts = _controller.Model.Geometry.Parts;
            int[] partIds = partNames.SelectMany(name => parts[name] is CompoundGeometryPart compound ? compound.SubPartNames :
                                                         new string[] { name }).Select(name => parts[name].PartId).ToArray();
            Selection selection = new Selection();
            selection.CurrentView = (int)ViewGeometryModelResults.Geometry;
            selection.SelectItem = vtkSelectItem.Part;
            if (partIds.Length > 0) selection.Add(new SelectionNodeIds(vtkSelectOperation.None, false, partIds));
            _controller.Selection = selection;
            SetPicking();
            _controller.HighlightSelection();
        }
        private void RunPartsTool()
        {
            string[] partNames = GetPickedPartNames(_controller.GetSelectionIds());
            if (partNames.Length == 0) { ShowHint(); return; }
            if (partNames.Length < 2 && NeedsMoreParts) throw new CaeException("Pick at least two parts.");
            _pickedPartNames = new string[0];
            _controller.ClearAllSelection();
            RunDialogTool(_tool, partNames);
        }

        // Dialogs and commands of the application
        private void RunDialogTool(CadModeTool tool, string[] partNames)
        {
            _controller.ClearAllSelection();
            foreach (var entry in _toolButtons) entry.Value.Checked = entry.Key == tool;
            _isInDialog = true;
            _bar.Enabled = false;
            ShowHint(GetTool(tool).Hint);
            _controller.SetSelectByToDefault();
            _controller.BeginCadEditStep(GetTool(tool).Name + (partNames == null ? "" : " " + GetPartsText(partNames)));
            try { _form.RunCadModeTool(tool, partNames); }
            catch
            {
                EndDialog();
                throw;
            }
            finally { _controller.EndCadEditStep(); }
            ShowHint(_form.IsCadModeDialogOpen() ? "Finish the open window to go on. What it changes is added to the list." : null);
            _camera = null;
        }
        // While a dialog is open or its command runs, the picks and the keys are not for the mode
        private bool IsWaitingForDialog()
        {
            if (!_isInDialog) return false;
            if (_form.IsCadModeDialogOpen())
            {
                double[] camera = View.GetCamera().Concat(new double[] { _vtk.Left, _vtk.Top, _vtk.Width, _vtk.Height }).ToArray();
                if (_camera == null || !_camera.SequenceEqual(camera)) { _camera = camera; PlaceOverlays(); }
                return true;
            }
            EndDialog();
            return false;
        }
        private void EndDialog()
        {
            _isInDialog = false;
            _bar.Enabled = true;
            _form.SetCadModeActive(true);
            CadModeTool tool = GetTool(_tool).Kind == CadModeToolKind.Dialog ? CadModeTool.Select : _tool;
            // The clean up would look for small holes again; it is started when it is asked for
            RunSafe(() => SetTool(tool == CadModeTool.Clean ? CadModeTool.Select : tool));
        }

        // The list of changes
        private int _changesVersion = -1;
        private int _numOfDoneChanges;
        private void ShowChanges()
        {
            if (_changesVersion == _controller.CadEditHistoryVersion && _changes.Visible) return;
            _changesVersion = _controller.CadEditHistoryVersion;
            //
            string[] steps = _controller.GetCadEditSteps(out _numOfDoneChanges);
            Size size = new Size((int)(200 * _scale), (int)(24 * _scale));
            // Only a list that is longer than its panel scrolls, and its lines leave room for the scroll bar
            bool isLong = (steps.Length + 3) * size.Height > Math.Max((int)(100 * _scale), _vtk.Height / 2);
            if (isLong) size.Width -= SystemInformation.VerticalScrollBarWidth + 4;
            _changes.SuspendLayout();
            foreach (Control control in _changes.Controls.OfType<Control>().ToArray()) { _changes.Controls.Remove(control); control.Dispose(); }
            Label title = new Label() { Text = "Changes", AutoSize = true };
            title.Font = new Font(_form.Font, FontStyle.Bold);
            title.Margin = new Padding((int)(6 * _scale), (int)(4 * _scale), 0, (int)(4 * _scale));
            _changes.Controls.Add(title);
            CadModeStepButton current = null;
            for (int i = 0; i <= steps.Length; i++)
            {
                int position = i;
                CadModeStepButton button = new CadModeStepButton(i == 0 ? "Start" : i + ". " + steps[i - 1], size);
                button.IsCurrent = i == _numOfDoneChanges;
                button.IsUndone = i > _numOfDoneChanges;
                button.Click += (s, e) => _form.BeginInvoke((Action)(() => RunSafe(() => GoToChange(position))));
                _toolTip.SetToolTip(button, button.Text + (button.IsCurrent ? "" : button.IsUndone ? " - click to make it again" : " - click to go back to it"));
                _changes.Controls.Add(button);
                if (button.IsCurrent) current = button;
            }
            if (!isLong) _changes.AutoScrollPosition = Point.Empty;
            _changes.AutoScroll = isLong;
            _changes.ResumeLayout();
            _changes.Visible = true;
            PlaceChanges();
            if (isLong) _changes.ScrollControlIntoView(current);
        }
        private void PlaceChanges()
        {
            // Beside the bar where there is room and below it in a narrow view
            int left = _vtk.Left + (int)(10 * _scale), top = _vtk.Top + (int)(10 * _scale);
            Size size = new Size((int)(230 * _scale), Math.Max((int)(100 * _scale), _vtk.Height / 2));
            if (_changes.MaximumSize != size) _changes.MaximumSize = size;
            if (left + _changes.Width + 6 > Math.Min(_bar.Left, _hintPanel.Left)) top = _hintPanel.Bottom + 6;
            Point location = new Point(left, top);
            if (_changes.Location != location) _changes.Location = location;
        }
        private List<Rectangle> GetTaken()
        {
            return _changes.Visible ? new List<Rectangle>() { _changes.Bounds } : new List<Rectangle>();
        }
        // Back or forward to the part as it was after a change; 0 is the part the mode was started with
        private void GoToChange(int position)
        {
            if (_isInDialog || _applying) return;
            if (_edit != null) CancelEdit();
            if (position == _numOfDoneChanges) return;
            //
            _applying = true;
            _form.Cursor = Cursors.WaitCursor;
            bool stateSet = _form.SetStateWorking("CAD edit...");
            try
            {
                if (position < _numOfDoneChanges) _controller.UndoCadEdit(_numOfDoneChanges - position);
                else _controller.RedoCadEdit(position - _numOfDoneChanges);
            }
            finally
            {
                if (stateSet) _form.SetStateReady("CAD edit...");
                _form.Cursor = Cursors.Default;
                _applying = false;
                ShowChanges();
            }
            CancelEdit();
        }
        private static string GetPartsText(string[] partNames)
        {
            return partNames.Length == 1 ? partNames[0] : partNames.Length + " parts";
        }
        // What a change did in a few words, with its value
        private string GetLabel(CadModeEdit edit, CadEdit cadEdit)
        {
            Func<double, string> number = value => Math.Round(value, 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (edit == null) return cadEdit.Operation == CadEditOperationEnum.Fill ? "Fill" : cadEdit.Operation.ToString();
            switch (edit.Kind)
            {
                case CadModeValue.Distance: return edit.TargetIds != null ? "Pull up to a face" : "Pull " + number(edit.Value);
                case CadModeValue.Diameter: return "Diameter " + number(edit.FirstValue) + " to " + number(edit.Value);
                case CadModeValue.Radius: return "Radius " + number(edit.FirstValue) + " to " + number(edit.Value);
                case CadModeValue.EdgeSize:
                    return (cadEdit.Operation == CadEditOperationEnum.Chamfer ? "Chamfer " : "Fillet ") + number(edit.Value);
                case CadModeValue.Box:
                    return (edit.Height < 0 ? "Cut box " : "Box ") + number(edit.Value) + " x " + number(edit.Value2) + " x " + number(Math.Abs(edit.Height));
                case CadModeValue.Cylinder:
                    return (edit.Height < 0 ? "Hole " : "Cylinder ") + number(edit.Value) + " x " + number(Math.Abs(edit.Height));
                case CadModeValue.Move: return "Move hole or body";
                case CadModeValue.MovePart: return (edit.Copies > 0 ? edit.Copies + " x copy " : "Move ") + GetPartsText(edit.PartNames);
                case CadModeValue.Align: return "Align " + edit.PartNames[0];
                case CadModeValue.Clean: return "Clean up " + edit.IncludedFeatures.Count() + " features";
                default: return "Midsurface " + edit.PartName;
            }
        }

        // Pull up to a face, and the other uses of the button beside the values
        private void SetExtraButton()
        {
            string text = null, tip = null;
            if (_edit.Kind == CadModeValue.Box || _edit.Kind == CadModeValue.Cylinder) { text = "Through"; tip = "Cut through the whole part"; }
            else if (_edit.Kind == CadModeValue.Distance) { text = "Up to"; tip = "Pull up to another face (U)"; }
            else if (_edit.Kind == CadModeValue.Align) { text = "Flip"; tip = "Turn the part around"; }
            _extraButton.Visible = text != null;
            if (text == null) return;
            _extraButton.Text = _extraButton.AccessibleName = text;
            _extraButton.Invalidate();
            _toolTip.SetToolTip(_extraButton, tip);
        }
        private void ExtraClicked()
        {
            if (_edit == null) return;
            if (_edit.Kind == CadModeValue.Distance)
            {
                _picksTarget = !_picksTarget;
                _extraButton.Checked = _picksTarget;
                SetPicking();
                ShowHint(_picksTarget ? "Click the face to pull up to. It may belong to another part." : null);
                if (_picksTarget) _vtk.Focus();
            }
            else if (_edit.Kind == CadModeValue.Align)
            {
                _edit.IsTouched = true;
                _edit.IsFlipped = !_edit.IsFlipped;
                UpdateEdit();
            }
            else CutThrough();
        }
        private void EndTargetPick()
        {
            _picksTarget = false;
            _extraButton.Checked = false;
            // What is pulled is shown as picked again
            _controller.Selection = _edit.Selection.DeepCopy(true, false);
            SetPicking();
            ShowHint();
            Draw();
        }
        private void TargetPicked(int[] ids)
        {
            int targetId = ids[ids.Length - 1];
            Selection selection = _controller.Selection.DeepCopy(true, false);
            CadModeFace face = GetFace(targetId);
            EndTargetPick();
            ClearTarget();
            if (_edit.GeometryIds.Contains(targetId)) throw new CaeException("Pick another face than the one that is pulled.");
            //
            if (face.IsPlane && _edit.Face != null && _edit.Face.IsPlane &&
                Math.Abs(Math.Abs(face.Normal.Dot(_edit.HandleDirection)) - 1) < 1E-6)
            {
                // To a parallel face the way is a distance as any other
                _edit.Value = Math.Round((face.Point - _edit.HandlePoint).Dot(_edit.HandleDirection), 6);
            }
            else
            {
                _edit.TargetFileName = _controller.WriteCadEditTarget(targetId, out _edit.TargetKernelId);
                _edit.TargetIds = new int[] { targetId };
                _edit.TargetSelection = selection;
                _edit.Operation = CadEditOperationEnum.PullTo;
                _edit.Info = "Up to the picked face of " + face.PartName;
                _edit.Value = 0;
            }
            _edit.IsTouched = true;
            ShowValues();
            UpdateEdit();
        }
        // A distance that is typed or dragged takes the place of the target
        private void ClearTarget()
        {
            if (_edit.TargetIds == null) return;
            //
            try { File.Delete(_edit.TargetFileName); }
            catch (IOException) { }     // a preview still reads it
            _edit.TargetIds = null;
            _edit.TargetSelection = null;
            _edit.TargetFileName = null;
            _edit.TargetKernelId = -1;
            _edit.Operation = CadEditOperationEnum.Pull;
            _edit.Info = null;
        }

        // Whole parts
        private List<double[][]> GetPartLines(IEnumerable<string> partNames)
        {
            List<double[][]> lines = new List<double[][]>();
            foreach (string partName in partNames)
            {
                BasePart part = _controller.Model.Geometry.Parts[partName];
                string[] names = part is CompoundGeometryPart compound ? compound.SubPartNames : new string[] { partName };
                foreach (string name in names)
                {
                    VisualizationData visualization = _controller.Model.Geometry.Parts[name].Visualization;
                    foreach (int[] cell in visualization.EdgeCells)
                        lines.Add(new double[][] { _controller.Model.Geometry.Nodes[cell[0]].Coor, _controller.Model.Geometry.Nodes[cell[1]].Coor });
                }
            }
            return lines;
        }
        private void StartMovePart(string[] partNames, CadModeEdit before)
        {
            Selection selection = _controller.Selection.DeepCopy(true, false);
            CloseEdit();
            CadModeEdit edit = new CadModeEdit(CadModeValue.MovePart, CadEditOperationEnum.Move, new Vector());
            edit.Selection = selection;
            edit.PartNames = partNames;
            edit.PartLines = GetPartLines(partNames);
            BoundingBox box = new BoundingBox();
            foreach (double[][] line in edit.PartLines) foreach (double[] point in line) box.IncludeCoor(point);
            edit.Center = new Vector((box.MinX + box.MaxX) / 2, (box.MinY + box.MaxY) / 2, (box.MinZ + box.MaxZ) / 2);
            // What was typed for the first parts is meant for the added one as well
            if (before != null)
            {
                edit.MoveBy = before.MoveBy;
                edit.IsTouched = before.IsTouched;
                edit.Turned = before.Turned;
                edit.TurnAxis = before.TurnAxis;
                edit.TurnAngle = before.TurnAngle;
                edit.Copies = before.Copies;
            }
            ShowHint("Drag an arrow or a ring, or type. Copies leaves the part where it is and adds that many. Enter applies.");
            Open(edit);
        }
        private void ShowMoveValues(CadModeField typed)
        {
            double[] values = _edit.MoveBy.Concat(new double[] { _edit.TurnAngle, _edit.Copies }).ToArray();
            for (int i = 0; i < 5; i++) if (_fields[i] != typed) _fields[i].SetValue(values[i]);
            string text = "Turn " + "XYZ"[_edit.TurnAxis] + " (°)";
            if (_labels[3].Text != text) _labels[3].Text = text;
        }
        private void MoveValuesTyped(double?[] values)
        {
            _edit.MoveBy = values.Take(3).Select(value => value.Value).ToArray();
            _edit.TurnAngle = values[3].Value;
            _edit.Copies = (int)Math.Round(Math.Max(-1, Math.Min(1000, values[4].Value)));
            UpdateEdit();
        }
        private Vector GetPartAnchor()
        {
            if (_edit.Kind == CadModeValue.MovePart) return _edit.Center + new Vector(_edit.MoveBy);
            return _edit.AlignTo.Point;
        }
        private Vector[] GetRing(int axis, double radius)
        {
            Vector a = CadModeEdit.GetGlobalAxis((axis + 1) % 3) * radius, b = CadModeEdit.GetGlobalAxis((axis + 2) % 3) * radius;
            return Enumerable.Range(0, 49).Select(i => GetPartAnchor() + a * Math.Cos(i * Math.PI / 24) + b * Math.Sin(i * Math.PI / 24)).ToArray();
        }
        private static DragEnum GetNoHandle(out int axis) { axis = 0; return DragEnum.None; }
        private DragEnum GetPartHandle(Point mouse, out int axis)
        {
            double pixel = GetPixelSize(), best = 9;
            DragEnum found = DragEnum.None;
            axis = 0;
            Vector anchor = GetPartAnchor();
            for (int i = 0; i < 3; i++)
            {
                // The arrows begin at the rings, where nothing else is in their way
                Vector direction = CadModeEdit.GetGlobalAxis(i);
                double distance = GetDistance(ToView(anchor + direction * (1.1 * RingPixels * pixel)),
                                              ToView(anchor + direction * (1.6 * RingPixels * pixel)), mouse) - 2;
                if (distance < best) { best = Math.Max(distance, 0); found = DragEnum.Axis; axis = i; }
                Vector[] ring = GetRing(i, RingPixels * pixel);
                for (int j = 0; j < ring.Length - 1; j++)
                {
                    distance = GetDistance(ToView(ring[j]), ToView(ring[j + 1]), mouse);
                    if (distance < best - 1E-6) { best = distance; found = DragEnum.Ring; axis = i; }
                }
            }
            return found;
        }
        private void StartPartDrag(DragEnum drag, int axis, Point mouse)
        {
            StartDrag(drag, mouse);
            _dragAxis = axis;
            if (drag == DragEnum.Axis) { _dragValue = _edit.MoveBy[axis]; return; }
            _edit.SetTurnAxis(axis);
            _dragValue = _edit.TurnAngle;
            ShowValues();
            if (!GetRingAngle(mouse, out _dragAngle)) EndDrag();
        }
        // The angle of the mouse on the plane of the ring; a ring seen from its side is turned by the way along it
        private bool GetRingAngle(Point mouse, out double angle)
        {
            Vector anchor = GetPartAnchor(), axis = CadModeEdit.GetGlobalAxis(_dragAxis), origin, direction;
            GetRay(mouse, out origin, out direction);
            double slope = direction.Dot(axis);
            angle = 0;
            if (Math.Abs(slope) < 0.08)
            {
                Vector along = axis.Cross(direction).Normalized;
                angle = (origin - anchor).Dot(along) / (RingPixels * GetPixelSize()) * 180 / Math.PI * (slope < 0 ? 1 : -1);
                return true;
            }
            Vector point = origin + direction * ((anchor - origin).Dot(axis) / slope) - anchor;
            angle = Math.Atan2(point.Dot(CadModeEdit.GetGlobalAxis((_dragAxis + 2) % 3)),
                               point.Dot(CadModeEdit.GetGlobalAxis((_dragAxis + 1) % 3))) * 180 / Math.PI;
            return true;
        }
        private void DragAxis(Point mouse)
        {
            double distance;
            if (!GetWayAlong(GetPartAnchor(), CadModeEdit.GetGlobalAxis(_dragAxis), mouse, out distance)) return;
            double step = GetStep(), value = Math.Round(Math.Round((_dragValue + distance) / step) * step, 9);
            if (value == _edit.MoveBy[_dragAxis]) return;
            _edit.IsTouched = true;
            _edit.MoveBy[_dragAxis] = value;
            ShowValues();
            UpdateEdit();
        }
        private void DragRing(Point mouse)
        {
            double angle;
            if (!GetRingAngle(mouse, out angle)) return;
            double value = Math.Round((_dragValue + angle - _dragAngle) / 5) * 5;
            value -= 360 * Math.Round(value / 360);
            if (value == _edit.TurnAngle) return;
            _edit.IsTouched = true;
            _edit.TurnAngle = value;
            ShowValues();
            UpdateEdit();
        }
        private void DrawParts(double pixel)
        {
            List<double[][]>[] axes = Enumerable.Range(0, 3).Select(i => new List<double[][]>()).ToArray();
            if (_edit.Kind == CadModeValue.MovePart)
            {
                Vector anchor = GetPartAnchor();
                for (int i = 0; i < 3; i++)
                {
                    Vector direction = CadModeEdit.GetGlobalAxis(i);
                    Vector start = anchor + direction * (1.1 * RingPixels * pixel);
                    if (Math.Abs(direction.Dot(new Vector(_vtk.GetViewPlaneNormal()).Normalized)) < 0.99)
                        AddArrow(axes[i], start, direction, 0.5 * RingPixels * pixel, 0.45);
                    Vector[] ring = GetRing(i, RingPixels * pixel);
                    for (int j = 0; j < ring.Length - 1; j++) axes[i].Add(Line(ring[j], ring[j + 1]));
                }
            }
            bool isClean = _edit.Kind == CadModeValue.Clean;
            _controller.DrawCadEditLines((_edit.Lines, isClean ? _hoverColor : _handleColor, isClean ? 5 : 2),
                                         (axes[0], _axisColors[0], 3), (axes[1], _axisColors[1], 3), (axes[2], _axisColors[2], 3));
        }

        // Align
        private void AlignFacePicked(int[] ids)
        {
            CadModeAlignFace picked = GetAlignFace(ids[ids.Length - 1]);
            if (_edit != null) CloseEdit();
            if (_alignFace == null)
            {
                _alignFace = picked;
                ShowHint("Now click the face of the other part it should line up with. Esc starts again.");
                return;
            }
            if (picked.PartName == _alignFace.PartName)
            {
                _alignFace = picked;
                throw new CaeException("Both faces belong to " + picked.PartName + ". Click a face of another part.");
            }
            if (picked.IsRound != _alignFace.IsRound) throw new CaeException("Pick two flat faces, or two round ones.");
            //
            CadModeEdit edit = new CadModeEdit(CadModeValue.Align, CadEditOperationEnum.Move, new Vector());
            edit.Selection = _controller.Selection.DeepCopy(true, false);
            edit.AlignFace = _alignFace;
            edit.AlignTo = picked;
            edit.PartNames = new string[] { _alignFace.PartName };
            edit.PartLines = GetPartLines(edit.PartNames);
            // The smaller turn: faces that look the same way are made flush, and others are put against each other
            double cos = _alignFace.Direction.Dot(picked.Direction);
            edit.IsFlipped = picked.IsRound ? cos < 0 : cos > 1E-6;
            _alignFace = null;
            ShowHint("Type a distance or flip the part. Enter applies.");
            Open(edit);
        }
        private CadModeAlignFace GetAlignFace(int id)
        {
            CadModeFace face = GetFace(id);
            CadModeAlignFace result = new CadModeAlignFace();
            result.PartName = _controller.GetTopGeometryPartName(face.PartName);
            result.Point = face.Point;
            result.Direction = face.Normal;
            if (face.IsPlane) return result;
            //
            int kernelId;
            string fileName = _controller.WriteCadEditTarget(id, out kernelId);
            try
            {
                double[] axis = Controller.GetCadEditFaceInfo(fileName, kernelId).Where(item => item.Name == "axis").
                                Select(item => item.Values).FirstOrDefault();
                if (axis == null) throw new CaeException("Click a flat face, or the wall of a hole or a shaft.");
                result.IsRound = true;
                result.Direction = new Vector(axis[3], axis[4], axis[5]).Normalized;
                Vector start = new Vector(axis);
                // The middle of the wall, on the axis
                IEnumerable<double> ways = face.Triangles.SelectMany(c => c).Select(p => (p - start).Dot(result.Direction));
                result.Point = start + result.Direction * ((ways.Min() + ways.Max()) / 2);
                return result;
            }
            finally { File.Delete(fileName); }
        }

        // Clean up
        private async void FindSmallFeatures()
        {
            int scan = _scan;
            List<(string Name, int Id, int[] KernelIds, string FileName)> files = new List<(string, int, int[], string)>();
            try
            {
                foreach (BasePart part in _controller.Model.Geometry.Parts.Values.ToArray())
                {
                    if (!part.Visible || !_controller.IsCadEditPart(part.Name)) continue;
                    files.Add((part.Name, part.PartId, part.Visualization.FaceKernelIds, _controller.WriteCadEditInput(part.Name)));
                }
                if (files.Count == 0) throw new CaeException("There is no solid part to look for small holes in.");
                ShowHint("Looking for small holes and fillets...");
                var found = await Task.Run(() => files.Select(file => Controller.FindCadEditSmallFeatures(file.FileName)).ToArray());
                if (_form.IsDisposed || !_active || _scan != scan || _tool != CadModeTool.Clean || _isInDialog) return;
                //
                CadModeEdit edit = new CadModeEdit(CadModeValue.Clean, CadEditOperationEnum.Clean, new Vector());
                edit.SmallFeatures = new List<CadModeSmallFeature>();
                for (int i = 0; i < files.Count; i++)
                {
                    BasePart part;
                    if (!_controller.Model.Geometry.Parts.TryGetValue(files[i].Name, out part)) continue;
                    foreach (var item in found[i]) edit.SmallFeatures.Add(GetSmallFeature(part, files[i].KernelIds, item));
                }
                if (edit.SmallFeatures.Count == 0)
                {
                    ShowHint("There are no round holes and no fillets in the visible parts.");
                    return;
                }
                // Small against the part; the largest ones are rarely meant
                BoundingBox box = _controller.Model.Geometry.BoundingBox;
                double size = GetNiceValue(0.03 * new Vector(box.GetXSize(), box.GetYSize(), box.GetZSize()).Length);
                edit.Value = size;
                edit.Value2 = size;
                ShowHint();
                Open(edit);
            }
            catch (CaeException ex) { ShowError(ex.Message); }
            catch (Exception ex) { ExceptionTools.Show(_form, ex); }
            finally { foreach (var file in files) File.Delete(file.FileName); }
        }
        private CadModeSmallFeature GetSmallFeature(BasePart part, int[] kernelIds, (bool IsHole, double Size, int[] KernelIds) item)
        {
            CadModeSmallFeature feature = new CadModeSmallFeature();
            feature.PartName = part.Name;
            feature.IsHole = item.IsHole;
            feature.Size = item.Size;
            int[] faceIds = item.KernelIds.Select(id => kernelIds == null ? id - 1 : Array.IndexOf(kernelIds, id)).Where(id => id >= 0).ToArray();
            feature.GeometryIds = faceIds.Select(id => FeMesh.GetGeometryId(id, (int)GeometryType.SolidSurface, part.PartId)).ToArray();
            foreach (int edgeId in faceIds.SelectMany(id => part.Visualization.FaceEdgeIds[id]).Distinct())
                foreach (Vector[] segment in new CadModeEdge(_controller.Model.Geometry, part, edgeId).Segments)
                    feature.Lines.Add(Line(segment[0], segment[1]));
            return feature;
        }
        private string DescribeSmallFeatures()
        {
            CadModeSmallFeature[] included = _edit.IncludedFeatures.ToArray();
            int holes = included.Count(item => item.IsHole);
            return holes + DescribeSizes(true, " holes", "diameter ") + ", " + (included.Length - holes) +
                   DescribeSizes(false, " fillets", "radius ");
        }
        // The sizes there are, so a limit need not be guessed
        private string DescribeSizes(bool areHoles, string name, string size)
        {
            double[] sizes = _edit.SmallFeatures.Where(item => item.IsHole == areHoles).Select(item => Math.Round(item.Size, 3)).ToArray();
            string text = " of " + sizes.Length + name;
            if (sizes.Length == 0) return text;
            return text + " (" + size + sizes.Min() + (sizes.Min() == sizes.Max() ? "" : " to " + sizes.Max()) + ")";
        }
        private void ToggleSmallFeature(int[] ids)
        {
            CadModeSmallFeature feature = _edit.SmallFeatures.FirstOrDefault(item => item.GeometryIds.Contains(ids[ids.Length - 1]));
            _controller.ClearAllSelection();
            _edit.IsTouched = true;
            if (feature != null) feature.IsToggled = !feature.IsToggled;
            UpdateEdit();
        }

        // Midsurface
        private void StartMidsurface(string partName)
        {
            CadModeEdit edit = new CadModeEdit(CadModeValue.Midsurface, CadEditOperationEnum.Midsurface, new Vector());
            edit.Selection = _controller.Selection.DeepCopy(true, false);
            edit.PartName = partName;
            edit.InputFileName = _controller.WriteCadEditInput(partName);
            ShowHint("The blue lines are the midsurface. Enter makes it a part of its own and hides the solid.");
            Open(edit);
        }

        // Applies what the edit does to whole parts, as one step of the undo; returns what there is to tell
        private string ApplyParts(CadModeEdit edit)
        {
            string told = null;
            _applying = true;
            _form.Cursor = Cursors.WaitCursor;
            bool stateSet = _form.SetStateWorking("CAD edit...");
            _controller.BeginCadEditStep(GetLabel(edit, null));
            try
            {
                if (edit.Kind == CadModeValue.Clean) told = ApplyClean(edit);
                else if (edit.Kind == CadModeValue.Midsurface)
                {
                    _controller.CadEditCommand(edit.GetCadEdit());
                    told = _controller.LastCadEditPartNames[0] + " was made. " + _controller.LastCadEditReport + " " +
                           _controller.Model.UnitSystem.LengthUnitAbbreviation + ": its shell section needs it.";
                    _controller.HideGeometryPartsCommand(new string[] { edit.PartName });
                }
                else
                {
                    // Turned about one point first and moved then
                    CadModeRigid rigid = edit.GetRigid();
                    Vector center = edit.Kind == CadModeValue.MovePart ? edit.Center : edit.AlignFace.Point, axis;
                    double angle = rigid.GetAngle(out axis);
                    double[] move = CadModeEdit.Clean(rigid.Apply(center) - center);
                    if (angle > 1E-9)
                        _controller.RotateGeometryPartsCommand(edit.PartNames, CadModeEdit.Clean(center), CadModeEdit.Clean(axis), angle, edit.Copies);
                    if (move.Any(value => value != 0)) _controller.TranslateGeometryPartsCommand(edit.PartNames, move, edit.Copies);
                }
            }
            finally
            {
                _controller.EndCadEditStep();
                if (stateSet) _form.SetStateReady("CAD edit...");
                _form.Cursor = Cursors.Default;
                _applying = false;
            }
            return told;
        }
        private string ApplyClean(CadModeEdit edit)
        {
            int removed = 0, total = 0;
            string error = null;
            foreach (var group in edit.IncludedFeatures.ToArray().GroupBy(item => item.PartName))
            {
                CadEdit cadEdit = new CadEdit();
                cadEdit.Operation = CadEditOperationEnum.Clean;
                cadEdit.PartName = group.Key;
                cadEdit.CreationIds = group.SelectMany(item => item.GeometryIds).ToArray();
                cadEdit.CreationData = new Selection();
                cadEdit.CreationData.CurrentView = (int)ViewGeometryModelResults.Geometry;
                cadEdit.CreationData.SelectItem = vtkSelectItem.GeometrySurface;
                cadEdit.CreationData.Add(new SelectionNodeIds(vtkSelectOperation.None, false, cadEdit.CreationIds, true,
                                                              GeometrySelectModeEnum.SelectId));
                int count = group.Count();
                total += count;
                try
                {
                    // Fillets that touch are closed together, so what the kernel counts are the gaps it left
                    _controller.CadEditCommand(cadEdit);
                    string[] words = (_controller.LastCadEditReport ?? "").Split(' ');
                    int left = 0;
                    if (words.Length == 4) left = int.Parse(words[3]) - int.Parse(words[1]);
                    removed += count - Math.Min(left, count);
                }
                catch (CaeException ex) { error = ex.Message; }
            }
            if (removed == 0 && error != null) throw new CaeException(error);
            return removed == total ? removed + " removed." :
                   removed + " of " + total + " removed. The faces around the others cannot close the gap.";
        }
    }
}
