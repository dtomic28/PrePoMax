// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using CaeGlobals;
using CaeMesh;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PrePoMax.CadMode
{
    // The edit that is open in the CAD mode: what was picked, the values and where the part is measured from
    class CadModeEdit
    {
        // Variables
        private readonly Vector _start;                     // where a moved hole or body was


        // Properties
        public CadModeValue Kind;
        public CadEditOperationEnum Operation;
        public int[] GeometryIds;
        public int[] KernelIds;
        public Selection Selection;
        public string PartName;
        public string InputFileName;
        public CadModeFace Face;
        // The value of a pull, a radius, an edge or the first size, the second size and the signed height
        public double Value, Value2, Height;
        public double FirstValue;
        // The arrow
        public Vector HandlePoint, HandleDirection;
        // The position on a flat face
        public Vector Position;
        public Vector[] Axes;
        public double[] HalfSizes = new double[2];
        public List<CadModeReference> References = new List<CadModeReference>();
        public CadModeReference[] Measured = new CadModeReference[2];
        public int[] Sides = new int[] { 1, 1 };
        // The preview
        public int Version;
        public int PreviewVersion = -1;
        public List<double[][]> Lines;
        public string Error;
        //
        // The face to pull up to
        public Selection TargetSelection;
        public int[] TargetIds;
        public string TargetFileName;
        public int TargetKernelId = -1;
        // Told beside the values, such as the thickness of a midsurface
        public string Info;
        // Whole parts: their edges, the handle, the way they are moved and turned - the last turn is still open - and the copies
        public string[] PartNames;
        public List<double[][]> PartLines;
        public Vector Center;
        public double[] MoveBy = new double[3];
        public CadModeRigid Turned = CadModeRigid.Identity;
        public int TurnAxis = 2;
        public double TurnAngle;
        public int Copies;
        // Two faces lined up
        public CadModeAlignFace AlignFace, AlignTo;
        public bool IsFlipped;
        // The clean up
        public List<CadModeSmallFeature> SmallFeatures;
        //
        // Drawn by the mode itself, without the kernel
        // Something was typed or dragged. A value that was only suggested is applied by Enter and OK, never by leaving it
        public bool IsTouched;
        public bool IsLocal { get { return Kind == CadModeValue.MovePart || Kind == CadModeValue.Align || Kind == CadModeValue.Clean; } }
        public bool HasPosition { get { return Kind == CadModeValue.Box || Kind == CadModeValue.Cylinder || Kind == CadModeValue.Move; } }
        public bool HasArrow { get { return !HasNoArrow; } }
        private bool HasNoArrow { get { return Kind == CadModeValue.Move || Kind >= CadModeValue.MovePart; } }
        public bool IsPreviewCurrent { get { return PreviewVersion == Version; } }
        public bool IsChanged
        {
            get
            {
                if (Kind == CadModeValue.Distance) return Value != 0 || Operation == CadEditOperationEnum.PullTo;
                if (Kind == CadModeValue.MovePart)
                {
                    Vector axis;
                    return new Vector(MoveBy).Length > 1E-9 || GetTurn().GetAngle(out axis) > 1E-9;
                }
                if (Kind == CadModeValue.Clean) return IncludedFeatures.Any();
                if (Kind == CadModeValue.Diameter || Kind == CadModeValue.Radius) return Value != FirstValue;
                if (Kind == CadModeValue.Move) return (Position - _start).Length > 1E-9;
                return true;
            }
        }
        // The value the arrow changes; a diameter grows by twice the way of the wall
        public double ArrowValue
        {
            get { return Kind == CadModeValue.Box || Kind == CadModeValue.Cylinder ? Height : Value; }
            set { if (Kind == CadModeValue.Box || Kind == CadModeValue.Cylinder) Height = value; else Value = value; }
        }
        public double ArrowFactor
        {
            get { return Kind == CadModeValue.Diameter ? (Face.IsConvex ? 2 : -2) : 1; }
        }
        public Vector ArrowStart
        {
            get
            {
                if (Kind == CadModeValue.Distance) return HandlePoint + HandleDirection * Value;
                if (Kind == CadModeValue.Diameter) return HandlePoint + HandleDirection * ((Value - FirstValue) / ArrowFactor);
                return HandlePoint;
            }
        }


        // Constructors
        public CadModeEdit(CadModeValue kind, CadEditOperationEnum operation, Vector start)
        {
            Kind = kind;
            Operation = operation;
            _start = start;
            Position = start;
        }


        // Methods
        public CadEdit GetCadEdit()
        {
            CadEdit edit = new CadEdit();
            edit.Operation = Operation;
            edit.CreationIds = GeometryIds;
            edit.CreationData = Selection;
            edit.PartName = PartName;
            edit.Value = Value;
            edit.TargetIds = TargetIds;
            edit.TargetData = TargetSelection;
            if (Kind == CadModeValue.Diameter) edit.Value = Math.Round((Value - FirstValue) / ArrowFactor, 9);
            else if (Kind == CadModeValue.Move) edit.Vector = Clean(Position - _start);
            else if (Kind == CadModeValue.Box || Kind == CadModeValue.Cylinder)
            {
                bool cut = Height < 0;
                if (Kind == CadModeValue.Box) edit.Operation = cut ? CadEditOperationEnum.CutBox : CadEditOperationEnum.AddBox;
                else edit.Operation = cut ? CadEditOperationEnum.CutCylinder : CadEditOperationEnum.AddCylinder;
                edit.Origin = Clean(Position);
                edit.Axis = Clean(HandleDirection * (cut ? -1 : 1));
                edit.XDirection = Clean(Axes[0]);
                edit.Height = Math.Abs(Height);
                edit.SizeX = Value;
                edit.SizeY = Value2;
                if (Kind == CadModeValue.Cylinder) edit.Value = Value / 2;
            }
            return edit;
        }
        // The noise of the last digits would show in the history and in a journal
        public static double[] Clean(Vector v)
        {
            return v.ToArray().Select(value => Math.Round(value, 9) + 0.0).ToArray();
        }

        // Whole parts
        public static Vector GetGlobalAxis(int axis) { return new Vector(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0); }
        public CadModeRigid GetTurn()
        {
            return Turned.Then(CadModeRigid.Turn(GetGlobalAxis(TurnAxis), TurnAngle * Math.PI / 180));
        }
        // Another ring goes on from where the last one left
        public void SetTurnAxis(int axis)
        {
            if (axis == TurnAxis) return;
            Turned = GetTurn();
            TurnAngle = 0;
            TurnAxis = axis;
        }
        public CadModeRigid GetRigid()
        {
            if (Kind == CadModeValue.MovePart)
                return CadModeRigid.TurnAbout(Center, GetTurn()).Then(CadModeRigid.Translation(new Vector(MoveBy)));
            // A flat face lies against the other one, or beside it, and a round one gets its axis
            Vector wanted = AlignTo.Direction * (AlignFace.IsRound == IsFlipped ? -1 : 1);
            CadModeRigid turn = CadModeRigid.TurnAbout(AlignFace.Point, CadModeRigid.TurnTo(AlignFace.Direction, wanted));
            Vector way = AlignTo.Point - AlignFace.Point, normal = AlignTo.Direction;
            Vector along = normal * way.Dot(normal);
            return turn.Then(CadModeRigid.Translation((AlignFace.IsRound ? way - along : along) + normal * Value));
        }
        public string GetLocalError()
        {
            if (Kind != CadModeValue.MovePart || Copies == 0) return null;
            Vector axis;
            if (Copies < 0 || Copies > 500) return "Enter up to 500 copies.";
            return new Vector(MoveBy).Length > 1E-9 && GetTurn().GetAngle(out axis) > 1E-9 ?
                   "Copies need a move or a turn, not both." : null;
        }
        public List<double[][]> GetLocalLines()
        {
            if (Kind == CadModeValue.Clean) return IncludedFeatures.SelectMany(feature => feature.Lines).ToList();
            List<double[][]> lines = new List<double[][]>();
            CadModeRigid step = GetRigid(), rigid = step;
            for (int i = 0; i < Math.Max(1, Math.Min(Copies, 50)); i++)
            {
                foreach (double[][] line in PartLines)
                    lines.Add(new double[][] { rigid.Apply(new Vector(line[0])).ToArray(), rigid.Apply(new Vector(line[1])).ToArray() });
                rigid = rigid.Then(step);
            }
            return lines;
        }
        // Small enough, or picked by hand
        public IEnumerable<CadModeSmallFeature> IncludedFeatures
        {
            get
            {
                return SmallFeatures.Where(feature => feature.IsToggled != (feature.Size <= (feature.IsHole ? Value : Value2) + 1E-6));
            }
        }

        // Position
        public void SetReferences(IEnumerable<CadModeEdge> edges, bool isFree)
        {
            foreach (CadModeEdge edge in edges)
            {
                if (edge.IsLine) References.Add(new CadModeReference() { Edge = edge, Point = edge.Start, IsLine = true });
                else if (edge.IsCircle) References.Add(new CadModeReference() { Edge = edge, Point = edge.GetCenter() });
            }
            // A body that is placed turns to the longest straight edge of its face
            CadModeReference longest = References.Where(r => r.IsLine).OrderByDescending(r => (r.Edge.End - r.Edge.Start).Length).
                                                  FirstOrDefault();
            if (isFree && longest != null) TurnTo(longest);
            MeasureFromNearestEdges();
        }
        public void MeasureFromNearestEdges()
        {
            for (int i = 0; i < 2; i++) MeasureFromNearest(i);
        }
        private void TurnTo(CadModeReference reference)
        {
            Vector along = (reference.Edge.End - reference.Edge.Start).Normalized;
            Axes = GetAxes(HandleDirection, along);
        }
        // The first axis is the global one nearest to the direction, so a width is a width on every face
        public static Vector[] GetAxes(Vector normal, Vector along)
        {
            Vector across = normal.Cross(along).Normalized;
            Vector[] axes = GetOrder(across) < GetOrder(along) ? new Vector[] { across, along } : new Vector[] { along, across };
            for (int i = 0; i < 2; i++)
            {
                double[] c = axes[i].ToArray();
                if (c.OrderByDescending(Math.Abs).First() < 0) axes[i] *= -1;
            }
            return axes;
        }
        private static int GetOrder(Vector v)
        {
            double[] c = v.ToArray();
            return Enumerable.Range(0, 3).OrderByDescending(i => Math.Abs(c[i])).First();
        }
        private void MeasureFromNearest(int axis)
        {
            CadModeReference nearest = References.Where(r => r.GetAxis(Axes) == axis).
                OrderBy(r => r.GetDistance(Position)).FirstOrDefault();
            if (nearest == null) nearest = References.Where(r => !r.IsLine).OrderBy(r => (Position - r.Point).Length).FirstOrDefault();
            if (nearest == null) nearest = new CadModeReference() { Point = Face.Point };
            Measured[axis] = nearest;
            UpdateSide(axis);
        }
        // Returns the axis that is measured from the picked edge now
        public int MeasureFrom(CadModeReference reference)
        {
            if (!reference.IsLine)
            {
                Measured[0] = Measured[1] = reference;
                UpdateSide(0);
                UpdateSide(1);
                return 0;
            }
            int axis = reference.GetAxis(Axes);
            if (axis < 0)
            {
                TurnTo(reference);
                axis = reference.GetAxis(Axes);
                MeasureFromNearest(1 - axis);
            }
            Measured[axis] = reference;
            UpdateSide(axis);
            return axis;
        }
        public bool CanMeasureFrom(CadModeReference reference)
        {
            return !reference.IsLine || Kind != CadModeValue.Move || reference.GetAxis(Axes) >= 0;
        }
        public void UpdateSide(int axis)
        {
            double value = (Position - Measured[axis].Point).Dot(Axes[axis]);
            if (Math.Abs(value) > 1E-9) Sides[axis] = Math.Sign(value);
        }
        // A box is measured from its side to an edge and everything else from its middle, as on a drawing
        public double GetHalf(int axis)
        {
            if (!Measured[axis].IsLine) return 0;
            if (Kind == CadModeValue.Box) return (axis == 0 ? Value : Value2) / 2;
            return HalfSizes[axis];
        }
        public double GetDistance(int axis)
        {
            return Sides[axis] * (Position - Measured[axis].Point).Dot(Axes[axis]) - GetHalf(axis);
        }
        public void SetDistance(int axis, double distance)
        {
            double wanted = Sides[axis] * (distance + GetHalf(axis));
            Position += Axes[axis] * (wanted - (Position - Measured[axis].Point).Dot(Axes[axis]));
        }
        public void DeleteInputFile()
        {
            try
            {
                if (InputFileName != null) File.Delete(InputFileName);
                if (TargetFileName != null) File.Delete(TargetFileName);
            }
            catch (IOException) { }     // a preview still reads it; the name is never used again
        }
    }
}
