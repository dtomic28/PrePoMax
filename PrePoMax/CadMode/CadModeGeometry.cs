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
    // A point or a direction of the part
    struct Vector
    {
        public double X, Y, Z;
        public Vector(double x, double y, double z) { X = x; Y = y; Z = z; }
        public Vector(double[] c) { X = c[0]; Y = c[1]; Z = c[2]; }
        //
        public double Length { get { return Math.Sqrt(Dot(this)); } }
        public Vector Normalized { get { double l = Length; return l == 0 ? this : this * (1 / l); } }
        public double Dot(Vector b) { return X * b.X + Y * b.Y + Z * b.Z; }
        public Vector Cross(Vector b) { return new Vector(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X); }
        public double[] ToArray() { return new double[] { X, Y, Z }; }
        public static Vector operator +(Vector a, Vector b) { return new Vector(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static Vector operator -(Vector a, Vector b) { return new Vector(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static Vector operator *(Vector a, double b) { return new Vector(a.X * b, a.Y * b, a.Z * b); }
    }

    // An edge of a face as it is drawn, in the order of its cells
    class CadModeEdge
    {
        public bool IsLine, IsCircle;
        public List<Vector[]> Segments = new List<Vector[]>();
        public Vector Start { get { return Segments[0][0]; } }
        public Vector End { get { return Segments[Segments.Count - 1][1]; } }
        //
        public CadModeEdge(FeMesh mesh, BasePart part, int edgeId)
        {
            VisualizationData visualization = part.Visualization;
            foreach (int cellId in visualization.EdgeCellIdsByEdge[edgeId])
            {
                int[] cell = visualization.EdgeCells[cellId];
                Segments.Add(new Vector[] { new Vector(mesh.Nodes[cell[0]].Coor), new Vector(mesh.Nodes[cell[1]].Coor) });
            }
            GeomCurveType type = visualization.EdgeTypes == null ? GeomCurveType.Unknown : visualization.EdgeTypes[edgeId];
            IsLine = type == GeomCurveType.Line;
            IsCircle = type == GeomCurveType.Circle && Segments.Count > 1;
        }
        // The middle of the circle through three of its points
        public Vector GetCenter()
        {
            Vector a = Segments[0][0], b = Segments[Segments.Count / 2][0], c = Segments[Segments.Count - 1][0];
            if (Segments.Count == 2) c = Segments[1][1];
            Vector ab = b - a, ac = c - a, n = ab.Cross(ac);
            double square = n.Dot(n);
            if (square == 0) return (a + b) * 0.5;
            return a + (n.Cross(ab) * ac.Dot(ac) + ac.Cross(n) * ab.Dot(ab)) * (0.5 / square);
        }
    }

    // A face as it is drawn: where the handle stands, the direction out of the material and the edges
    class CadModeFace
    {
        public string PartName;
        public bool IsPlane, IsConvex;
        public Vector Point, Normal;
        public List<Vector[]> Triangles = new List<Vector[]>();
        public List<CadModeEdge> Edges = new List<CadModeEdge>();
        //
        public CadModeFace(FeMesh mesh, BasePart part, int faceId)
        {
            PartName = part.Name;
            VisualizationData visualization = part.Visualization;
            double area = 0;
            Vector center = new Vector(), sum = new Vector();
            foreach (int cellId in visualization.CellIdsByFace[faceId])
            {
                Vector[] c = visualization.Cells[cellId].Take(3).Select(id => new Vector(mesh.Nodes[id].Coor)).ToArray();
                Vector n = GetNormal(c);
                area += n.Length;
                sum += n;
                center += GetMiddle(c) * n.Length;
                Triangles.Add(c);
            }
            if (area > 0) center *= 1 / area;
            foreach (int edgeId in visualization.FaceEdgeIds[faceId]) Edges.Add(new CadModeEdge(mesh, part, edgeId));
            //
            IsPlane = visualization.FaceTypes != null && visualization.FaceTypes[faceId] == GeomFaceType.Plane;
            if (IsPlane) { Point = center; Normal = sum.Normalized; }
            else
            {
                // The middle of a curved face lies off the face, so the nearest triangle stands for it
                Vector[] nearest = Triangles.OrderBy(c => (GetMiddle(c) - center).Length).First();
                Point = GetMiddle(nearest);
                Normal = GetNormal(nearest).Normalized;
            }
            // The normals of a face that bulges out of the material spread from its middle
            IsConvex = Triangles.Sum(c => GetNormal(c).Dot(GetMiddle(c) - center)) > 0;
        }
        public static Vector GetNormal(Vector[] c) { return (c[1] - c[0]).Cross(c[2] - c[0]); }
        public static Vector GetMiddle(Vector[] c) { return (c[0] + c[1] + c[2]) * (1.0 / 3); }
        // The distance along the ray to the face, or infinity
        public double Intersect(Vector origin, Vector direction)
        {
            double best = double.PositiveInfinity;
            foreach (Vector[] c in Triangles)
            {
                Vector a = c[1] - c[0], b = c[2] - c[0], p = direction.Cross(b);
                double d = a.Dot(p);
                if (Math.Abs(d) < 1E-30) continue;
                Vector t = origin - c[0], q = t.Cross(a);
                double u = t.Dot(p) / d, v = direction.Dot(q) / d;
                if (u < 0 || v < 0 || u + v > 1) continue;
                best = Math.Min(best, b.Dot(q) / d);
            }
            return best;
        }
    }

    // What a position on a face is measured from: a straight edge, or the middle of a round one
    class CadModeReference
    {
        public CadModeEdge Edge;
        public Vector Point;
        public bool IsLine;
        // To the edge itself, so a short edge far away is not taken for one that passes by
        public double GetDistance(Vector position)
        {
            Vector direction = Edge.End - Edge.Start;
            double t = Math.Max(0, Math.Min(1, (position - Edge.Start).Dot(direction) / direction.Dot(direction)));
            return (Edge.Start + direction * t - position).Length;
        }
        // The axis across the edge, or -1 for a point, which gives both, and for an edge in another direction
        public int GetAxis(Vector[] axes)
        {
            if (!IsLine) return -1;
            Vector direction = (Edge.End - Edge.Start).Normalized;
            for (int i = 0; i < 2; i++) if (Math.Abs(direction.Dot(axes[i])) < 1E-4) return i;
            return -1;
        }
    }

    // A turn and a move
    class CadModeRigid
    {
        // Variables
        private readonly Vector[] _rows;
        private readonly Vector _move;


        // Constructors
        public CadModeRigid(Vector[] rows, Vector move)
        {
            _rows = rows;
            _move = move;
        }


        // Methods
        public static CadModeRigid Identity { get { return Turn(new Vector(1, 0, 0), 0); } }
        public static CadModeRigid Translation(Vector move) { return new CadModeRigid(Identity._rows, move); }
        // About an axis through the origin, the angle in radians
        public static CadModeRigid Turn(Vector axis, double angle)
        {
            Vector a = axis.Normalized;
            double c = Math.Cos(angle), s = Math.Sin(angle), t = 1 - c;
            return new CadModeRigid(new Vector[]
            {
                new Vector(t * a.X * a.X + c, t * a.X * a.Y - s * a.Z, t * a.X * a.Z + s * a.Y),
                new Vector(t * a.X * a.Y + s * a.Z, t * a.Y * a.Y + c, t * a.Y * a.Z - s * a.X),
                new Vector(t * a.X * a.Z - s * a.Y, t * a.Y * a.Z + s * a.X, t * a.Z * a.Z + c)
            }, new Vector());
        }
        public static CadModeRigid TurnAbout(Vector center, CadModeRigid turn)
        {
            return Translation(center * -1).Then(turn).Then(Translation(center));
        }
        // The shortest turn that takes one direction to the other
        public static CadModeRigid TurnTo(Vector from, Vector to)
        {
            Vector axis = from.Normalized.Cross(to.Normalized);
            double cos = Math.Max(-1, Math.Min(1, from.Normalized.Dot(to.Normalized)));
            if (axis.Length < 1E-9)
            {
                if (cos > 0) return Identity;
                axis = from.Cross(Math.Abs(from.Normalized.X) < 0.9 ? new Vector(1, 0, 0) : new Vector(0, 1, 0));
            }
            return Turn(axis, Math.Acos(cos));
        }
        public Vector Rotate(Vector v) { return new Vector(_rows[0].Dot(v), _rows[1].Dot(v), _rows[2].Dot(v)); }
        public Vector Apply(Vector p) { return Rotate(p) + _move; }
        public CadModeRigid Then(CadModeRigid next)
        {
            Vector[] columns = new Vector[] { new Vector(1, 0, 0), new Vector(0, 1, 0), new Vector(0, 0, 1) }.
                               Select(axis => next.Rotate(Rotate(axis))).ToArray();
            return new CadModeRigid(new Vector[]
            {
                new Vector(columns[0].X, columns[1].X, columns[2].X), new Vector(columns[0].Y, columns[1].Y, columns[2].Y),
                new Vector(columns[0].Z, columns[1].Z, columns[2].Z)
            }, next.Apply(_move));
        }
        // The axis and the angle in radians, from 0 to 180 degrees
        public double GetAngle(out Vector axis)
        {
            Vector[] r = _rows;
            Vector skew = new Vector(r[2].Y - r[1].Z, r[0].Z - r[2].X, r[1].X - r[0].Y);
            double angle = Math.Atan2(skew.Length / 2, (r[0].X + r[1].Y + r[2].Z - 1) / 2);
            if (skew.Length > 1E-6) axis = skew.Normalized;
            else
            {
                // Half a turn: the largest column of (R + 1) / 2 lies along the axis
                Vector[] columns = new Vector[] { new Vector(r[0].X + 1, r[1].X, r[2].X), new Vector(r[0].Y, r[1].Y + 1, r[2].Y),
                                                  new Vector(r[0].Z, r[1].Z, r[2].Z + 1) };
                axis = columns.OrderByDescending(c => c.Length).First().Normalized;
            }
            return angle;
        }
    }

    // A small hole or a chain of fillets the clean up found
    class CadModeSmallFeature
    {
        public string PartName;
        public bool IsHole;
        public double Size;
        public int[] GeometryIds;
        public bool IsToggled;
        public List<double[][]> Lines = new List<double[][]>();
    }

    // What the parts are lined up by: a flat face or the axis of a round one
    class CadModeAlignFace
    {
        public string PartName;
        public bool IsRound;
        public Vector Point, Direction;


        // Methods
        public static CadModeAlignFace Create(Controller controller, int geometryId)
        {
            int[] itemTypePartIds = FeMesh.GetItemTypePartIdsFromGeometryId(geometryId);
            CadModeFace face = new CadModeFace(controller.Model.Geometry,
                                               controller.Model.Geometry.GetPartFromId(itemTypePartIds[2]), itemTypePartIds[0]);
            CadModeAlignFace result = new CadModeAlignFace();
            result.PartName = controller.GetTopGeometryPartName(face.PartName);
            result.Point = face.Point;
            result.Direction = face.Normal;
            if (face.IsPlane) return result;
            //
            int kernelId;
            string fileName = controller.WriteCadEditTarget(geometryId, out kernelId);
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
        // The smaller turn: faces that look the same way are made flush, and others are put against each other
        public bool IsFlippedTo(CadModeAlignFace target)
        {
            double cos = Direction.Dot(target.Direction);
            return IsRound ? cos < 0 : cos > 1E-6;
        }
        public CadModeRigid GetRigid(CadModeAlignFace target, bool isFlipped, double distance)
        {
            // A flat face lies against the other one, or beside it, and a round one gets its axis
            Vector wanted = target.Direction * (IsRound == isFlipped ? -1 : 1);
            CadModeRigid turn = CadModeRigid.TurnAbout(Point, CadModeRigid.TurnTo(Direction, wanted));
            Vector way = target.Point - Point, along = target.Direction * way.Dot(target.Direction);
            return turn.Then(CadModeRigid.Translation((IsRound ? way - along : along) + target.Direction * distance));
        }
    }

    enum CadModeTool
    {
        Select,
        Pull,
        Move,
        Fill,
        Fillet,
        Chamfer,
        Box,
        Cylinder,
        Offset,
        // Parts
        MovePart,
        Align,
        Mirror,
        Scale,
        Split,
        Join,
        Compound,
        Hide,
        ShowAll,
        Delete,
        // Prepare
        Clean,
        Midsurface,
        Repair,
        SplitFace,
        MergeFaces,
        DeleteFaces,
        FlipFace,
        ToShell,
        ToSolid,
        Check
    }

    enum CadModeGroup
    {
        Shape,
        Parts,
        Prepare
    }

    // What happens with a tool: an edit in the view, picked parts and then an action, or a dialog of the application
    enum CadModeToolKind
    {
        Edit,
        Parts,
        Dialog
    }

    enum CadModeValue
    {
        Distance,
        Diameter,
        Radius,
        EdgeSize,
        Box,
        Cylinder,
        Move,
        MovePart,
        Align,
        Clean,
        Midsurface
    }
}
