// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using CaeGlobals;
using CaeJob;
using CaeMesh;
using PrePoMax.Commands;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PrePoMax
{
    // The direct modelling of solid CAD parts, run by the worker process cadEdit.exe - see cadEdit\cadEdit.cpp
    public partial class Controller
    {
        // While the CAD mode is on, the geometry and the annotations as they were before each command, as a split dialog
        // keeps them, so that a command can be undone without replaying the history. The commands of one step of the user
        // share a number and are undone together
        private class CadEditUndoState
        {
            public Command Command;
            public int Step;
            public string Label;
            public FeMesh Geometry;
            public AnnotationContainer Annotations;
            // A moved part tells its mesh where it was
            public Dictionary<string, AffineTransform> MeshTransforms;
        }
        [NonSerialized] private List<CadEditUndoState> _cadEditUndoStates;
        [NonSerialized] private CadEditUndoState _capturedCadEditUndoState;
        [NonSerialized] private int _cadEditStep;
        [NonSerialized] private int _cadEditStepDepth;
        [NonSerialized] private string _cadEditStepLabel;
        // The steps that were taken back, the next one first, and a number that changes with the steps
        [NonSerialized] private List<(string Label, Command[] Commands)> _cadEditRedoSteps;
        [NonSerialized] private bool _isRedoingCadEdit;
        [NonSerialized] private int _cadEditHistoryVersion;
        private const int MaxNumberOfCadEditUndoStates = 30;
        // What the last edit told about its result, such as how many holes were removed or the thickness of a midsurface
        [NonSerialized] private string _lastCadEditReport;
        [NonSerialized] private string[] _lastCadEditPartNames;
        public string LastCadEditReport { get { return _lastCadEditReport; } }
        public string[] LastCadEditPartNames { get { return _lastCadEditPartNames; } }


        // Undo
        public void BeginCadEditUndo()
        {
            _cadEditUndoStates = new List<CadEditUndoState>();
            _cadEditRedoSteps = new List<(string, Command[])>();
            _cadEditHistoryVersion++;
        }
        public void EndCadEditUndo()
        {
            _cadEditUndoStates = null;
            _cadEditRedoSteps = null;
            _capturedCadEditUndoState = null;
        }
        // The label tells the user what the step did; without one it is the name of its last command
        public void BeginCadEditStep(string label = null)
        {
            if (_cadEditStepDepth++ > 0) return;
            _cadEditStep++;
            _cadEditStepLabel = label;
        }
        public void EndCadEditStep()
        {
            _cadEditStepDepth--;
        }
        // Called for every command that is recorded, also for those of the dialogs the mode opens
        public void CaptureCadEditUndoState(Command command)
        {
            _capturedCadEditUndoState = null;
            if (_cadEditUndoStates == null || !(command is PreprocessCommand) || _model == null || _model.Geometry == null) return;
            //
            _capturedCadEditUndoState = new CadEditUndoState();
            _capturedCadEditUndoState.Command = command;
            _capturedCadEditUndoState.Geometry = _model.Geometry.DeepCopy();
            _capturedCadEditUndoState.Annotations = _annotations.DeepClone();
            if (_model.Mesh != null)
                _capturedCadEditUndoState.MeshTransforms =
                    _model.Mesh.Parts.ToDictionary(entry => entry.Key, entry => entry.Value.GeometryToMeshTransform);
        }
        public void KeepCadEditUndoState(Command command)
        {
            CadEditUndoState state = _capturedCadEditUndoState;
            _capturedCadEditUndoState = null;
            if (_cadEditUndoStates == null || state == null || state.Command != command) return;
            //
            if (_cadEditStepDepth == 0) _cadEditStep++;
            state.Step = _cadEditStep;
            state.Label = (_cadEditStepDepth > 0 ? _cadEditStepLabel : null) ?? command.Name;
            // A new change takes the place of those that were taken back
            if (!_isRedoingCadEdit) _cadEditRedoSteps.Clear();
            _cadEditHistoryVersion++;
            _cadEditUndoStates.Add(state);
            // A step is forgotten as a whole
            while (_cadEditUndoStates.Count > MaxNumberOfCadEditUndoStates && _cadEditUndoStates[0].Step != _cadEditStep)
            {
                int step = _cadEditUndoStates[0].Step;
                _cadEditUndoStates.RemoveAll(item => item.Step == step);
            }
        }
        // The history must still end with the command, or the model put back would not be the model the history builds
        public bool CanUndoCadEdit
        {
            get
            {
                if (_cadEditUndoStates == null || _cadEditUndoStates.Count == 0) return false;
                if (_cadEditUndoStates[_cadEditUndoStates.Count - 1].Command == _commands.LastExecutedCommand) return true;
                // A split dialog has an undo of its own, which takes commands off the end
                HashSet<Command> active = new HashSet<Command>(_commands.GetActiveCommands());
                while (_cadEditUndoStates.Count > 0 && !active.Contains(_cadEditUndoStates[_cadEditUndoStates.Count - 1].Command))
                {
                    _cadEditUndoStates.RemoveAt(_cadEditUndoStates.Count - 1);
                    _cadEditRedoSteps.Clear();
                    _cadEditHistoryVersion++;
                }
                return _cadEditUndoStates.Count > 0 &&
                       _cadEditUndoStates[_cadEditUndoStates.Count - 1].Command == _commands.LastExecutedCommand;
            }
        }
        public int CadEditHistoryVersion { get { return _cadEditHistoryVersion; } }
        /// <summary>
        /// Returns what every step did, those that were taken back at the end, and how many of them are done.
        /// </summary>
        public string[] GetCadEditSteps(out int numOfDoneSteps)
        {
            numOfDoneSteps = 0;
            if (_cadEditUndoStates == null) return new string[0];
            List<string> labels = _cadEditUndoStates.GroupBy(item => item.Step).Select(group => group.Last().Label).ToList();
            numOfDoneSteps = labels.Count;
            labels.AddRange(_cadEditRedoSteps.Select(step => step.Label));
            return labels.ToArray();
        }
        // The geometry is put back at once, however many steps are taken back
        public void UndoCadEdit(int numOfSteps = 1)
        {
            if (!CanUndoCadEdit || numOfSteps < 1) return;
            //
            int[] steps = _cadEditUndoStates.Select(item => item.Step).Distinct().ToArray();
            steps = steps.Skip(Math.Max(0, steps.Length - numOfSteps)).ToArray();
            foreach (int step in steps.Reverse())
            {
                CadEditUndoState[] states = _cadEditUndoStates.Where(item => item.Step == step).ToArray();
                _cadEditRedoSteps.Insert(0, (states[states.Length - 1].Label, states.Select(item => item.Command).ToArray()));
                _form.WriteDataToOutput(states[states.Length - 1].Label + " was undone.");
            }
            int first = _cadEditUndoStates.FindIndex(item => item.Step == steps[0]);
            int count = _cadEditUndoStates.Count - first;
            CadEditUndoState state = _cadEditUndoStates[first];
            _cadEditUndoStates.RemoveRange(first, count);
            _cadEditHistoryVersion++;
            if (state.MeshTransforms != null && _model.Mesh != null)
            {
                foreach (var entry in _model.Mesh.Parts)
                {
                    AffineTransform transform;
                    if (state.MeshTransforms.TryGetValue(entry.Key, out transform)) entry.Value.GeometryToMeshTransform = transform;
                }
            }
            RestoreGeometryBeforeLastCommand(state.Geometry, state.Annotations, count);
        }
        public bool CanRedoCadEdit { get { return _cadEditRedoSteps != null && _cadEditRedoSteps.Count > 0; } }
        // Forward the commands are executed again, and each keeps its state as it did the first time
        public void RedoCadEdit(int numOfSteps = 1)
        {
            for (int i = 0; i < numOfSteps && CanRedoCadEdit; i++)
            {
                var step = _cadEditRedoSteps[0];
                BeginCadEditStep(step.Label);
                _isRedoingCadEdit = true;
                try
                {
                    foreach (Command command in step.Commands)
                    {
                        CaptureCadEditUndoState(command);
                        _commands.Redo();
                        if (_commands.LastExecutedCommand != command)
                            throw new CaeException("The change '" + step.Label + "' could not be made again.");
                        KeepCadEditUndoState(command);
                    }
                    _cadEditRedoSteps.RemoveAt(0);
                }
                catch
                {
                    // What follows was made on a part that is not there now
                    _cadEditRedoSteps.Clear();
                    throw;
                }
                finally
                {
                    _isRedoingCadEdit = false;
                    _cadEditHistoryVersion++;
                    EndCadEditStep();
                }
            }
        }


        // Edit
        public void CadEditCommand(CadEdit cadEdit)
        {
            CCadEdit comm = new CCadEdit(cadEdit);
            _commands.AddAndExecute(comm);
        }
        public void ApplyCadEdit(CadEdit cadEdit)
        {
            _lastCadEditReport = null;
            _lastCadEditPartNames = null;
            if (!cadEdit.UsesPart)
            {
                // In order for the Regenerate history to work perform the selection
                cadEdit.CreationIds = GetCadEditSelectionIds(cadEdit.CreationData);
                if (cadEdit.Operation == CadEditOperationEnum.PullTo)
                    cadEdit.TargetIds = GetCadEditSelectionIds(cadEdit.TargetData);
            }
            //
            string error = cadEdit.CheckValidity();
            if (error != null) throw new CaeException(error);
            //
            int[] kernelIds = null;
            GeometryPart part;
            if (cadEdit.UsesPart) part = GetCadEditPart(cadEdit.PartName);
            else part = GetCadEditPart(cadEdit.CreationIds, cadEdit.UsesEdges, out kernelIds);
            //
            string workDirectory = _settings.GetWorkDirectory();
            if (workDirectory == null || !Directory.Exists(workDirectory))
                throw new CaeException("The work directory does not exist.");
            //
            string inputFileName = Tools.GetNonExistentRandomFileName(workDirectory, ".brep");
            string outputFileName = null;
            string dividedFileName = null;
            string targetFileName = null;
            int targetId = -1;
            try
            {
                SuppressExplodedView(new string[] { part.Name });
                try { File.WriteAllText(inputFileName, part.CADFileData); }
                finally { ResumeExplodedViews(false); }
                if (cadEdit.Operation == CadEditOperationEnum.PullTo)
                    targetFileName = WriteCadEditTarget(cadEdit.TargetIds[0], out targetId);
                outputFileName = Tools.GetNonExistentRandomFileName(workDirectory, ".brep");
                //
                RunCadEditor(part.Name, GetCadEditorArgument(cadEdit, kernelIds, inputFileName, outputFileName,
                                                                targetFileName, targetId), workDirectory);
                if (cadEdit.Operation == CadEditOperationEnum.Midsurface)
                {
                    ImportMidsurface(part, outputFileName);
                    return;
                }
                // Closed faces are divided as on an import, or the next pick would name other faces
                dividedFileName = SplitClosedFacesOfBrep(outputFileName);
                if (NumOfAutomaticSplitFaces > 1 && dividedFileName == outputFileName)
                    throw new CaeException("The periodic faces of the part '" + part.Name + "' could not be split.");
                ReplacePartGeometryFromFile(part, dividedFileName, true);
            }
            finally
            {
                foreach (string fileName in new string[] { inputFileName, outputFileName, dividedFileName, targetFileName })
                {
                    if (fileName != null && File.Exists(fileName)) File.Delete(fileName);
                }
            }
            //
            CheckAndUpdateModelValidity();
        }
        private int[] GetCadEditSelectionIds(Selection selection)
        {
            if (selection == null) throw new NotSupportedException("The selection does not contain any selection data.");
            _selection = selection.DeepCopy(true, false);
            int[] ids = GetSelectionIds();
            _selection.Clear();
            return ids;
        }
        /// <summary>
        /// Writes the part of the target face to a file, which the caller deletes, and gives the id the kernel knows the face
        /// by. The part may be a shell as well.
        /// </summary>
        public string WriteCadEditTarget(int geometryId, out int kernelId)
        {
            int[] itemTypePartIds = FeMesh.GetItemTypePartIdsFromGeometryId(geometryId);
            GeometryPart part = _model.Geometry.GetPartFromId(itemTypePartIds[2]) as GeometryPart;
            if (part == null || !part.IsCADPart || part.CADFileData == null || !((GeometryType)itemTypePartIds[1]).IsSurface())
                throw new CaeException("Select a face of a CAD part.");
            if (GetCompoundPartNamesBySubPartName().ContainsKey(part.Name))
                throw new CaeException("A face of a compound cannot be used here yet.");
            kernelId = GetSplitGeometryKernelId(geometryId);
            string fileName = Tools.GetNonExistentRandomFileName(GetCadEditWorkDirectory(), ".brep");
            SuppressExplodedView(new string[] { part.Name });
            try { File.WriteAllText(fileName, part.CADFileData); }
            finally { ResumeExplodedViews(false); }
            return fileName;
        }
        private string GetCadEditWorkDirectory()
        {
            string workDirectory = _settings.GetWorkDirectory();
            if (workDirectory == null || !Directory.Exists(workDirectory))
                throw new CaeException("Set an existing work directory in Tools - Settings - Solver first.");
            return workDirectory;
        }
        // The midsurface is a shell part of its own, named after the solid, which stays as it is
        private void ImportMidsurface(GeometryPart part, string brepFileName)
        {
            Guid? targetGroupId = GetLastOrderedDictionaryItemParentGroupId(_model.Geometry.Parts, new string[] { part.Name });
            HashSet<string> oldPartNames = CaptureOrderedDictionaryItemNamesForGroupPlacement(_model.Geometry.Parts, targetGroupId);
            string[] importedPartNames = ImportBrepPartFile(brepFileName, false);
            if (importedPartNames == null) throw new CaeException("The midsurface could not be imported.");
            //
            List<string> partNames = new List<string>();
            foreach (string importedPartName in importedPartNames)
            {
                BasePart importedPart = _model.Geometry.Parts[importedPartName];
                string partName = _model.GetReservedPartNames().GetNextNumberedKey(part.Name + "_Midsurface");
                importedPart.Name = partName;
                _model.Geometry.Parts.Replace(importedPartName, partName, importedPart);
                partNames.Add(partName);
            }
            _lastCadEditPartNames = partNames.ToArray();
            MoveAddedOrderedDictionaryItemsToGroup(_model.Geometry.Parts, oldPartNames, targetGroupId);
            UpdateAfterImport(".brep");
            CheckAndUpdateModelValidity();
        }
        public bool IsCadEditPart(string partName)
        {
            GeometryPart part = _model.Geometry.Parts[partName] as GeometryPart;
            return part != null && part.IsCADPart && !(part is CompoundGeometryPart) &&
                   (part.PartType == PartType.Solid || part.PartType == PartType.SolidAsShell) &&
                   !GetCompoundPartNamesBySubPartName().ContainsKey(partName);
        }
        // The compound part a sub-part belongs to, or the part itself
        public string GetTopGeometryPartName(string partName)
        {
            string compoundPartName;
            return GetCompoundPartNamesBySubPartName().TryGetValue(partName, out compoundPartName) ? compoundPartName : partName;
        }
        /// <summary>
        /// Joins solids that touch into one: they become a compound, whose bodies are then fused. The compound leaves the parts
        /// it was made of in the model, so they are removed.
        /// </summary>
        public void JoinGeometryPartsCommands(string[] partNames)
        {
            HashSet<string> before = new HashSet<string>(_model.Geometry.Parts.Keys);
            CreateAndImportCompoundPartCommand(partNames);
            CompoundGeometryPart compound = _model.Geometry.Parts.Values.OfType<CompoundGeometryPart>().
                                            FirstOrDefault(part => !before.Contains(part.Name));
            if (compound == null) throw new CaeException("The parts could not be joined.");
            FuseBodiesCommand(compound.Name, compound.SubPartNames.ToArray());
            string[] left = partNames.Where(name => _model.Geometry.Parts.ContainsKey(name)).ToArray();
            if (left.Length > 0) RemoveGeometryPartsCommand(left);
        }
        private GeometryPart GetCadEditPart(string partName)
        {
            BasePart basePart;
            if (_model.Geometry == null || !_model.Geometry.Parts.TryGetValue(partName, out basePart))
                throw new CaeException("The geometry part '" + partName + "' does not exist.");
            //
            GeometryPart part = basePart as GeometryPart;
            if (part == null || !part.IsCADPart || part is CompoundGeometryPart ||
                (part.PartType != PartType.Solid && part.PartType != PartType.SolidAsShell))
                throw new CaeException("Only a solid CAD part can be edited.");
            if (GetCompoundPartNamesBySubPartName().ContainsKey(partName))
                throw new CaeException("A sub-part of a compound cannot be edited yet.");
            return part;
        }
        private GeometryPart GetCadEditPart(int[] geometryIds, bool edges, out int[] kernelIds)
        {
            int partId = -1;
            HashSet<int> ids = new HashSet<int>();
            foreach (int geometryId in geometryIds)
            {
                int[] itemTypePartIds = FeMesh.GetItemTypePartIdsFromGeometryId(geometryId);
                GeometryType geometryType = (GeometryType)itemTypePartIds[1];
                if (edges ? !geometryType.IsEdge() : !geometryType.IsSurface())
                    throw new CaeException(edges ? "Select edges only." : "Select faces only.");
                if (partId != -1 && partId != itemTypePartIds[2])
                    throw new CaeException("Select the faces or edges of one part only.");
                partId = itemTypePartIds[2];
                ids.Add(GetSplitGeometryKernelId(geometryId));
            }
            kernelIds = ids.OrderBy(id => id).ToArray();
            return GetCadEditPart(_model.Geometry.GetPartFromId(partId).Name);
        }
        private static string GetCadEditorArgument(CadEdit cadEdit, int[] kernelIds, string inputFileName,
                                                   string outputFileName, string targetFileName = null,
                                                   int targetId = -1)
        {
            string name;
            List<string> values = new List<string>();
            Action<double> add = value => values.Add(value.ToString("R", CultureInfo.InvariantCulture));
            if (cadEdit.IsPrimitive)
            {
                name = cadEdit.IsBox ? "BOX" : "CYLINDER";
                values.Add(cadEdit.IsCut ? "CUT" : "FUSE");
                foreach (double value in cadEdit.Origin) add(value);
                foreach (double value in cadEdit.Axis) add(value);
                if (cadEdit.IsBox)
                {
                    foreach (double value in cadEdit.XDirection) add(value);
                    add(cadEdit.SizeX);
                    add(cadEdit.SizeY);
                }
                else add(cadEdit.Value);
                add(cadEdit.Height);
            }
            else
            {
                name = cadEdit.Operation == CadEditOperationEnum.PullTo ? "UPTO" : cadEdit.Operation.ToString().ToUpperInvariant();
                if (cadEdit.Operation == CadEditOperationEnum.PullTo)
                {
                    values.Add("\"" + targetFileName + "\"");
                    values.Add(targetId.ToString(CultureInfo.InvariantCulture));
                }
                else if (cadEdit.Operation == CadEditOperationEnum.Move) foreach (double value in cadEdit.Vector) add(value);
                else add(cadEdit.Value);
                if (kernelIds != null) values.AddRange(kernelIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
            }
            return name + " \"" + inputFileName + "\" \"" + outputFileName + "\" " + string.Join(" ", values);
        }
        private void RunCadEditor(string partName, string argument, string workDirectory)
        {
            const string errorPrefix = "Error: ";
            string error = null;
            JobStatus jobStatus = _jobRunner.Run(partName, Tools.GetStartupPath() + Globals.CadEditor, argument,
                                                 workDirectory, data =>
            {
                foreach (string line in (data ?? "").Split('\n'))
                {
                    int index = line.IndexOf(errorPrefix);
                    if (index >= 0) error = line.Substring(index + errorPrefix.Length).Trim();
                    index = line.IndexOf("Removed ");
                    if (index < 0) index = line.IndexOf("Thickness ");
                    if (index >= 0) _lastCadEditReport = line.Substring(index).Trim();
                }
                _form.WriteDataToOutput(data);
            });
            if (jobStatus != JobStatus.OK)
                throw new CaeException(error ?? "The CAD edit of the part '" + partName + "' failed.");
        }


        // Preview
        public int[] GetCadEditKernelIds(int[] geometryIds)
        {
            return geometryIds.Select(GetSplitGeometryKernelId).Distinct().ToArray();
        }
        /// <summary>
        /// Writes the part to a file of the work directory that previews of its edits read; the caller deletes it.
        /// </summary>
        public string WriteCadEditInput(string partName)
        {
            GeometryPart part = GetCadEditPart(partName);
            string fileName = Tools.GetNonExistentRandomFileName(GetCadEditWorkDirectory(), ".brep");
            SuppressExplodedView(new string[] { part.Name });
            try { File.WriteAllText(fileName, part.CADFileData); }
            finally { ResumeExplodedViews(false); }
            return fileName;
        }
        /// <summary>
        /// Returns the edges the edit would add to the part, or the reason it cannot be made. Safe on any thread: the ids
        /// are the kernel ids, and nothing of the model is read.
        /// </summary>
        public static List<double[][]> PreviewCadEdit(CadEdit cadEdit, int[] kernelIds, string inputFileName, out string error,
                                                      out string report, string targetFileName = null, int targetId = -1)
        {
            report = null;
            string fileName = Path.ChangeExtension(inputFileName, Guid.NewGuid().ToString("N") + ".lines");
            try
            {
                error = RunCadEditorQuietly(GetCadEditorArgument(cadEdit, kernelIds, inputFileName, fileName,
                                                                  targetFileName, targetId));
                List<double[][]> lines = new List<double[][]>();
                if (error != null) return lines;
                //
                foreach (string line in File.ReadAllLines(fileName))
                {
                    if (line.StartsWith("#")) { report = line.Substring(1).Trim(); continue; }
                    double[] values = ParseNumbers(line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                    for (int i = 0; i + 5 < values.Length; i += 3)
                    {
                        lines.Add(new double[][] { new double[] { values[i], values[i + 1], values[i + 2] },
                                                   new double[] { values[i + 3], values[i + 4], values[i + 5] } });
                    }
                }
                return lines;
            }
            finally { if (File.Exists(fileName)) File.Delete(fileName); }
        }
        /// <summary>
        /// Returns what the kernel knows of a face, one entry a line - see WriteInfo in cadEdit\cadEdit.cpp.
        /// </summary>
        public static List<(string Name, string Text, double[] Values)> GetCadEditFaceInfo(string inputFileName, int kernelId)
        {
            string fileName = Path.ChangeExtension(inputFileName, Guid.NewGuid().ToString("N") + ".info");
            try
            {
                var info = new List<(string, string, double[])>();
                if (RunCadEditorQuietly("INFO \"" + inputFileName + "\" \"" + fileName + "\" 0 " + kernelId) != null) return info;
                foreach (string line in File.ReadAllLines(fileName))
                {
                    string[] items = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (items.Length < 2) continue;
                    if (items[0] == "feature") info.Add((items[0], items[1], null));
                    else info.Add((items[0], null, ParseNumbers(items.Skip(1))));
                }
                return info;
            }
            finally { if (File.Exists(fileName)) File.Delete(fileName); }
        }
        /// <summary>
        /// Returns the round holes and the fillets of the part: the diameter or the radius and the kernel ids of the faces.
        /// </summary>
        public static List<(bool IsHole, double Size, int[] KernelIds)> FindCadEditSmallFeatures(string inputFileName)
        {
            string fileName = Path.ChangeExtension(inputFileName, Guid.NewGuid().ToString("N") + ".info");
            try
            {
                string error = RunCadEditorQuietly("FIND \"" + inputFileName + "\" \"" + fileName + "\" 0");
                if (error != null) throw new CaeException(error);
                return File.ReadAllLines(fileName).Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)).
                       Where(items => items.Length > 2).Select(items => (items[0] == "hole", ParseNumbers(items.Skip(1).Take(1))[0],
                       items.Skip(2).Select(int.Parse).ToArray())).ToList();
            }
            finally { if (File.Exists(fileName)) File.Delete(fileName); }
        }
        private static double[] ParseNumbers(IEnumerable<string> items)
        {
            return items.Select(item => double.Parse(item, CultureInfo.InvariantCulture)).ToArray();
        }
        // Without the output window and the job of the application, which a command uses; returns the reason of a failure
        private static string RunCadEditorQuietly(string argument)
        {
            ProcessStartInfo info = new ProcessStartInfo(Tools.GetStartupPath() + Globals.CadEditor, argument);
            info.CreateNoWindow = true;
            info.UseShellExecute = false;
            info.RedirectStandardOutput = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            using (Process process = Process.Start(info))
            {
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode == 0) return null;
                int index = output.LastIndexOf("Error: ");
                return index < 0 ? "The CAD kernel could not make this edit." : output.Substring(index + 7).Trim();
            }
        }


        // Display
        /// <summary>
        /// Draws lines over the highlighted selection; the next change of the selection takes them off the screen.
        /// </summary>
        public void DrawCadEditLines(params (List<double[][]> Lines, Color Color, float Width)[] groups)
        {
            HighlightSelection();
            int count = 0;
            foreach (var group in groups)
            {
                List<double[][]> lines = group.Lines;
                if (lines == null || lines.Count == 0) continue;
                //
                vtkControl.vtkMaxActorData data = new vtkControl.vtkMaxActorData();
                data.Name = "cadEditLines" + count++;
                data.Layer = vtkControl.vtkRendererLayer.Selection;
                data.Color = group.Color;
                data.KeepOwnColor = true;
                data.LineWidth = group.Width;
                data.CanHaveElementEdges = false;
                data.BackfaceCulling = false;
                data.Pickable = false;
                data.Geometry.Nodes.Ids = Enumerable.Range(0, 2 * lines.Count).ToArray();
                data.Geometry.Nodes.Coor = lines.SelectMany(line => line).ToArray();
                data.Geometry.Cells.CellNodeIds = Enumerable.Range(0, lines.Count).
                                                  Select(i => new int[] { 2 * i, 2 * i + 1 }).ToArray();
                data.Geometry.Cells.Types = Enumerable.Repeat((int)vtkCellType.VTK_LINE, lines.Count).ToArray();
                //
                ApplyLighting(data);
                _form.Add3DCells(data);
            }
        }
    }
}
