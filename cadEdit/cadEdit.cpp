// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

// The direct modelling operations of the CAD edit prototype. A worker process, as NetGenMesher.exe is: it reads one
// brep file, changes the solid and writes one brep file, so a fault of the kernel never reaches PrePoMax.
//
//   cadEdit PULL    <in> <out> <distance> <faceId> ...      positive is out of the material
//   cadEdit FILL    <in> <out> 0          <faceId> ...      removes the faces and closes the gap
//   cadEdit ROUND   <in> <out> <radius>   <faceId> ...      gives a fillet between flat faces another radius
//   cadEdit MOVE    <in> <out> <dx> <dy> <dz> <faceId>      moves the hole or the free standing body of the face
//   cadEdit INFO    <in> <out> 0          <faceId>          describes the face and the hole or body it belongs to
//   cadEdit FILLET  <in> <out> <radius>   <edgeId> ...
//   cadEdit CHAMFER <in> <out> <distance> <edgeId> ...
//   cadEdit UPTO    <in> <out> <targetFile> <targetFaceId> <faceId> ...   pulls flat faces up to the surface of a face
//   cadEdit CLEAN   <in> <out> 0          <faceId> ...      removes groups of faces, leaving those that cannot be closed
//   cadEdit FIND    <in> <out> 0                            lists the round holes and the fillets with their sizes
//   cadEdit LIST    <in> <out> 0                            prints the faces and the edges with their ids, for tests
//   cadEdit MIDSURFACE <in> <out> 0                         the surface in the middle of a thin solid
//   cadEdit BOX      <in> <out> FUSE|CUT <x> <y> <z> <ax> <ay> <az> <ux> <uy> <uz> <size1> <size2> <height>
//   cadEdit CYLINDER <in> <out> FUSE|CUT <x> <y> <z> <ax> <ay> <az> <radius> <height>
//
// Ids are the one based ids of TopExp::MapShapes, which are the kernel ids of PrePoMax. The exit code is 0 only when a
// valid solid was written. An <out> that ends with .lines gets the edges the result does not share with the part, one
// polyline a line, for a preview; a line of it that starts with # tells something about the result.

// Before OpenCASCADE, which includes it without the text conversions
#include <windows.h>

#include <BRepAdaptor_Curve.hxx>
#include <BRepAdaptor_Surface.hxx>
#include <BRepAlgoAPI_BuilderAlgo.hxx>
#include <BRepAlgoAPI_Common.hxx>
#include <BRepAlgoAPI_Cut.hxx>
#include <BRepAlgoAPI_Defeaturing.hxx>
#include <BRepAlgoAPI_Fuse.hxx>
#include <BRepAlgoAPI_Splitter.hxx>
#include <BRepBndLib.hxx>
#include <BRepBuilderAPI_MakeFace.hxx>
#include <BRepBuilderAPI_MakeSolid.hxx>
#include <BRepBuilderAPI_Sewing.hxx>
#include <BRepBuilderAPI_Transform.hxx>
#include <BRepCheck_Analyzer.hxx>
#include <BRepClass_FaceClassifier.hxx>
#include <BRepFilletAPI_MakeChamfer.hxx>
#include <BRepFilletAPI_MakeFillet.hxx>
#include <BRepGProp.hxx>
#include <BRepLib.hxx>
#include <BRepOffset_MakeOffset.hxx>
#include <BRepPrimAPI_MakeBox.hxx>
#include <BRepPrimAPI_MakeCylinder.hxx>
#include <BRepPrimAPI_MakePrism.hxx>
#include <BRepTools.hxx>
#include <BRep_Builder.hxx>
#include <Bnd_Box.hxx>
#include <GCPnts_TangentialDeflection.hxx>
#include <GProp_GProps.hxx>
#include <ShapeUpgrade_UnifySameDomain.hxx>
#include <Standard_Failure.hxx>
#include <TopExp.hxx>
#include <TopExp_Explorer.hxx>
#include <TopTools_IndexedDataMapOfShapeListOfShape.hxx>
#include <TopTools_IndexedMapOfShape.hxx>
#include <TopoDS.hxx>
#include <gp_Ax2.hxx>
#include <gp_Cylinder.hxx>
#include <gp_Pln.hxx>

#include <algorithm>
#include <cmath>
#include <functional>
#include <fstream>
#include <iostream>
#include <set>
#include <sstream>
#include <stdexcept>
#include <string>
#include <vector>

namespace
{
const double Tolerance = 1e-3;
const double SplineTolerance = 1e-2;

double GetVolume(const TopoDS_Shape& shape)
{
    GProp_GProps properties;
    BRepGProp::VolumeProperties(shape, properties);
    return properties.Mass();
}

int CountShapes(const TopoDS_Shape& shape, TopAbs_ShapeEnum type)
{
    TopTools_IndexedMapOfShape map;
    TopExp::MapShapes(shape, type, map);
    return map.Extent();
}

TopoDS_Shape GetById(const TopoDS_Shape& shape, TopAbs_ShapeEnum type, int id)
{
    TopTools_IndexedMapOfShape map;
    TopExp::MapShapes(shape, type, map);
    if (id < 1 || id > map.Extent()) throw std::runtime_error("The id " + std::to_string(id) + " does not exist.");
    return map(id);
}

// A result is a solid again: a boolean leaves it in a compound and an offset may leave it as a shell
TopoDS_Shape ToSolid(const TopoDS_Shape& shape)
{
    if (shape.IsNull()) throw std::runtime_error("The operation gave no shape.");
    //
    int numOfSolids = CountShapes(shape, TopAbs_SOLID);
    if (numOfSolids > 1) throw std::runtime_error("The operation would leave more than one solid.");
    if (numOfSolids == 1) return TopExp_Explorer(shape, TopAbs_SOLID).Current();
    //
    TopExp_Explorer explorer(shape, TopAbs_SHELL);
    if (!explorer.More()) throw std::runtime_error("The operation left no solid.");
    TopoDS_Solid solid = BRepBuilderAPI_MakeSolid(TopoDS::Shell(explorer.Current())).Solid();
    BRepLib::OrientClosedSolid(solid);
    return solid;
}

TopoDS_Shape Unify(const TopoDS_Shape& shape)
{
    ShapeUpgrade_UnifySameDomain unify(shape, true, true, false);
    unify.Build();
    return unify.Shape();
}

void Check(const TopoDS_Shape& shape)
{
    if (!BRepCheck_Analyzer(shape).IsValid()) throw std::runtime_error("The result is not a valid solid.");
    if (GetVolume(shape) <= 0) throw std::runtime_error("The result has no volume.");
}

TopoDS_Shape Boolean(const TopoDS_Shape& shape, const TopoDS_Shape& tool, bool fuse)
{
    double before = GetVolume(shape);
    TopoDS_Shape result;
    if (fuse)
    {
        BRepAlgoAPI_Fuse operation(shape, tool);
        if (!operation.IsDone() || operation.HasErrors()) throw std::runtime_error("The union failed.");
        result = operation.Shape();
    }
    else
    {
        BRepAlgoAPI_Cut operation(shape, tool);
        if (!operation.IsDone() || operation.HasErrors()) throw std::runtime_error("The subtraction failed.");
        result = operation.Shape();
    }
    result = ToSolid(Unify(result));
    if (std::abs(GetVolume(result) - before) <= 1e-9 * before)
        throw std::runtime_error("The tool does not change the solid.");
    return result;
}

// Some CAD systems export a cylinder as a spline surface. All of its normals are perpendicular to one axis then, and
// all of its points lie at one distance along them from it
bool GetCylinder(const TopoDS_Face& face, gp_Cylinder& cylinder)
{
    BRepAdaptor_Surface surface(face);
    if (surface.GetType() == GeomAbs_Cylinder)
    {
        cylinder = surface.Cylinder();
        return true;
    }
    if (surface.GetType() != GeomAbs_BSplineSurface && surface.GetType() != GeomAbs_BezierSurface &&
        surface.GetType() != GeomAbs_SurfaceOfRevolution && surface.GetType() != GeomAbs_SurfaceOfExtrusion) return false;
    //
    double u1, u2, v1, v2;
    BRepTools::UVBounds(face, u1, u2, v1, v2);
    const int count = 7;
    std::vector<gp_Pnt> points;
    std::vector<gp_Vec> normals;
    for (int i = 0; i < count; i++)
    {
        for (int j = 0; j < count; j++)
        {
            gp_Pnt point;
            gp_Vec du, dv;
            surface.D1(u1 + (u2 - u1) * (i + 0.5) / count, v1 + (v2 - v1) * (j + 0.5) / count, point, du, dv);
            gp_Vec normal = du.Crossed(dv);
            if (normal.Magnitude() < 1e-12) return false;
            points.push_back(point);
            normals.push_back(normal.Normalized());
        }
    }
    size_t widest = 0;
    for (size_t i = 1; i < normals.size(); i++)
        if (normals[0].Dot(normals[i]) < normals[0].Dot(normals[widest])) widest = i;
    gp_Vec axis = normals[0].Crossed(normals[widest]);
    // A half turned by exactly 180 degrees has no axis in its first and last normal
    for (size_t i = 1; i < normals.size() && axis.Magnitude() < 0.1; i++) axis = normals[0].Crossed(normals[i]);
    if (axis.Magnitude() < 1e-2) return false;
    axis.Normalize();
    //
    gp_Vec turn = normals[widest] - normals[0];
    double radius = gp_Vec(points[0], points[widest]).Dot(turn) / turn.SquareMagnitude();
    gp_Pnt center = points[0].Translated(normals[0] * -radius);
    for (size_t i = 0; i < points.size(); i++)
    {
        gp_Vec offset(center, points[i].Translated(normals[i] * -radius));
        if (std::abs(normals[i].Dot(axis)) > 1e-3 || offset.Crossed(axis).Magnitude() > SplineTolerance) return false;
    }
    if (std::abs(radius) < SplineTolerance) return false;
    cylinder = gp_Cylinder(gp_Ax3(center, gp_Dir(axis)), std::abs(radius));
    return true;
}

// Two axes on one line; the kernel asks for the same direction as well
bool IsCoaxial(const gp_Ax1& first, const gp_Ax1& second)
{
    return first.Direction().IsParallel(second.Direction(), 1e-3) &&
           gp_Lin(first).Distance(second.Location()) < SplineTolerance;
}

bool IsSameCylinder(const TopoDS_Face& first, const TopoDS_Face& second)
{
    gp_Cylinder cylinder, other;
    if (!GetCylinder(first, cylinder) || !GetCylinder(second, other)) return false;
    return std::abs(cylinder.Radius() - other.Radius()) < SplineTolerance &&
           IsCoaxial(cylinder.Axis(), other.Axis());
}

// The kernel moves every face that continues a moved one smoothly, so a flat face beside a fillet would take the fillet
// and the face behind it along. The pieces of one cylinder, which PrePoMax divides, are meant to move together and are
// added to the faces. True is returned when a smooth neighbour that was not picked remains
bool AddCylinderPieces(const TopoDS_Shape& shape, std::vector<TopoDS_Face>& faces)
{
    TopTools_IndexedDataMapOfShapeListOfShape facesOfEdges;
    TopExp::MapShapesAndAncestors(shape, TopAbs_EDGE, TopAbs_FACE, facesOfEdges);
    TopTools_IndexedMapOfShape picked;
    for (const TopoDS_Face& face : faces) picked.Add(face);
    //
    bool hasSmoothNeighbour = false;
    for (int i = 1; i <= picked.Extent(); i++)
    {
        TopoDS_Face face = TopoDS::Face(picked(i));
        for (TopExp_Explorer explorer(face, TopAbs_EDGE); explorer.More(); explorer.Next())
        {
            const TopoDS_Edge& edge = TopoDS::Edge(explorer.Current());
            for (const TopoDS_Shape& neighbour : facesOfEdges.FindFromKey(edge))
            {
                if (picked.Contains(neighbour)) continue;
                const TopoDS_Face& other = TopoDS::Face(neighbour);
                if (BRepLib::ContinuityOfFaces(edge, face, other, 1e-3) == GeomAbs_C0) continue;
                if (IsSameCylinder(face, other)) picked.Add(other);
                else hasSmoothNeighbour = true;
            }
        }
    }
    faces.clear();
    for (int i = 1; i <= picked.Extent(); i++) faces.push_back(TopoDS::Face(picked(i)));
    return hasSmoothNeighbour;
}

// The faces beside the pulled ones are extended or trimmed to follow them
TopoDS_Shape PullByOffset(const TopoDS_Shape& shape, const std::vector<TopoDS_Face>& faces, double distance)
{
    BRepOffset_MakeOffset offset;
    offset.Initialize(shape, 0.0, Tolerance, BRepOffset_Skin, false, false, GeomAbs_Intersection);
    for (const TopoDS_Face& face : faces) offset.SetOffsetOnFace(face, distance);
    offset.MakeOffsetShape();
    if (!offset.IsDone()) throw std::runtime_error("The faces beside the pulled face cannot follow it.");
    return ToSolid(offset.Shape());
}

TopoDS_Shape PullByPrism(const TopoDS_Shape& shape, const std::vector<TopoDS_Face>& faces, double distance)
{
    TopoDS_Shape result = shape;
    for (const TopoDS_Face& face : faces)
    {
        BRepAdaptor_Surface surface(face);
        if (surface.GetType() != GeomAbs_Plane) throw std::runtime_error("This curved face cannot be pulled on its own.");
        gp_Pln plane = surface.Plane();
        gp_Dir normal = plane.Axis().Direction();
        if (!plane.Position().Direct()) normal.Reverse();
        if (face.Orientation() == TopAbs_REVERSED) normal.Reverse();
        result = Boolean(result, BRepPrimAPI_MakePrism(face, gp_Vec(normal) * distance).Shape(), distance > 0);
    }
    return result;
}

typedef TopTools_IndexedDataMapOfShapeListOfShape FacesOfEdges;

FacesOfEdges GetFacesOfEdges(const TopoDS_Shape& shape)
{
    FacesOfEdges facesOfEdges;
    TopExp::MapShapesAndAncestors(shape, TopAbs_EDGE, TopAbs_FACE, facesOfEdges);
    return facesOfEdges;
}

TopoDS_Shape RemoveFaces(const TopoDS_Shape& shape, const std::vector<TopoDS_Face>& faces,
                         BRepAlgoAPI_Defeaturing& defeaturing)
{
    defeaturing.SetShape(shape);
    for (const TopoDS_Face& face : faces) defeaturing.AddFaceToRemove(face);
    defeaturing.Build();
    if (!defeaturing.IsDone() || defeaturing.HasErrors()) throw std::runtime_error("The gap could not be closed.");
    TopoDS_Shape result = ToSolid(defeaturing.Shape());
    if (CountShapes(result, TopAbs_FACE) >= CountShapes(shape, TopAbs_FACE))
        throw std::runtime_error("The faces around the picked ones cannot close the gap.");
    return result;
}

// A fillet between two flat faces, described by the planes, so it can be made again after they have moved
struct Round
{
    TopoDS_Face face, sides[2];
    gp_Pln planes[2];
    gp_Ax1 axis;
    double radius;
};

gp_Vec GetOutwardNormal(const TopoDS_Face& face)
{
    gp_Pln plane = BRepAdaptor_Surface(face).Plane();
    gp_Vec normal(plane.Axis().Direction());
    if (!plane.Position().Direct()) normal.Reverse();
    if (face.Orientation() == TopAbs_REVERSED) normal.Reverse();
    return normal;
}

bool GetRound(const FacesOfEdges& facesOfEdges, const TopoDS_Face& face, Round& round)
{
    gp_Cylinder cylinder;
    if (!GetCylinder(face, cylinder)) return false;
    TopTools_IndexedMapOfShape sides;
    for (TopExp_Explorer explorer(face, TopAbs_EDGE); explorer.More(); explorer.Next())
    {
        const TopoDS_Edge& edge = TopoDS::Edge(explorer.Current());
        for (const TopoDS_Shape& neighbour : facesOfEdges.FindFromKey(edge))
        {
            if (!neighbour.IsSame(face) &&
                BRepLib::ContinuityOfFaces(edge, face, TopoDS::Face(neighbour), 1e-3) != GeomAbs_C0) sides.Add(neighbour);
        }
    }
    if (sides.Extent() != 2) return false;
    for (int i = 0; i < 2; i++)
    {
        round.sides[i] = TopoDS::Face(sides(i + 1));
        BRepAdaptor_Surface side(round.sides[i]);
        if (side.GetType() != GeomAbs_Plane) return false;
        round.planes[i] = side.Plane();
    }
    round.face = face;
    round.axis = cylinder.Axis();
    round.radius = cylinder.Radius();
    return true;
}

bool IsSamePlane(const gp_Pln& first, const gp_Pln& second)
{
    return first.Axis().IsParallel(second.Axis(), 1e-6) && first.Distance(second.Location()) < Tolerance;
}

// The edge where the planes of the fillet meet; of several the one nearest to where the fillet was
TopoDS_Shape MakeRounds(const TopoDS_Shape& shape, const std::vector<Round>& rounds)
{
    FacesOfEdges facesOfEdges = GetFacesOfEdges(shape);
    BRepFilletAPI_MakeFillet fillet(shape);
    for (const Round& round : rounds)
    {
        TopoDS_Edge best;
        double bestDistance = 0;
        for (int i = 1; i <= facesOfEdges.Extent(); i++)
        {
            const TopTools_ListOfShape& faces = facesOfEdges(i);
            if (faces.Extent() != 2) continue;
            BRepAdaptor_Surface first(TopoDS::Face(faces.First())), second(TopoDS::Face(faces.Last()));
            if (first.GetType() != GeomAbs_Plane || second.GetType() != GeomAbs_Plane) continue;
            gp_Pln a = first.Plane(), b = second.Plane();
            if (!(IsSamePlane(a, round.planes[0]) && IsSamePlane(b, round.planes[1])) &&
                !(IsSamePlane(a, round.planes[1]) && IsSamePlane(b, round.planes[0]))) continue;
            BRepAdaptor_Curve curve(TopoDS::Edge(facesOfEdges.FindKey(i)));
            double distance = curve.Value((curve.FirstParameter() + curve.LastParameter()) / 2).
                              Distance(round.axis.Location());
            if (best.IsNull() || distance < bestDistance)
            {
                best = TopoDS::Edge(facesOfEdges.FindKey(i));
                bestDistance = distance;
            }
        }
        if (best.IsNull()) throw std::runtime_error("The faces of the fillet do not meet any more.");
        fillet.Add(round.radius, best);
    }
    fillet.Build();
    if (!fillet.IsDone()) throw std::runtime_error("The fillet does not fit; try a smaller radius.");
    TopoDS_Shape result = ToSolid(fillet.Shape());
    Check(result);
    return result;
}

TopoDS_Shape ChangeRounds(const TopoDS_Shape& shape, const std::vector<int>& ids, double radius)
{
    FacesOfEdges facesOfEdges = GetFacesOfEdges(shape);
    std::vector<Round> rounds;
    std::vector<TopoDS_Face> faces;
    for (int id : ids)
    {
        Round round;
        if (!GetRound(facesOfEdges, TopoDS::Face(GetById(shape, TopAbs_FACE, id)), round))
            throw std::runtime_error("Only a fillet between two flat faces can get another radius.");
        faces.push_back(round.face);
        round.radius = radius;
        rounds.push_back(round);
    }
    BRepAlgoAPI_Defeaturing defeaturing;
    return MakeRounds(RemoveFaces(shape, faces, defeaturing), rounds);
}

// The fillets that continue the flat face are taken off, the sharp face is pulled and the fillets are made again
TopoDS_Shape PullWithRounds(const TopoDS_Shape& shape, const TopoDS_Face& face, double distance)
{
    if (BRepAdaptor_Surface(face).GetType() != GeomAbs_Plane) throw std::runtime_error("the face is not flat");
    gp_Vec move = GetOutwardNormal(face) * distance;
    FacesOfEdges facesOfEdges = GetFacesOfEdges(shape);
    TopTools_IndexedMapOfShape neighbours;
    for (TopExp_Explorer explorer(face, TopAbs_EDGE); explorer.More(); explorer.Next())
    {
        const TopoDS_Edge& edge = TopoDS::Edge(explorer.Current());
        for (const TopoDS_Shape& neighbour : facesOfEdges.FindFromKey(edge))
        {
            if (!neighbour.IsSame(face) &&
                BRepLib::ContinuityOfFaces(edge, face, TopoDS::Face(neighbour), 1e-3) != GeomAbs_C0) neighbours.Add(neighbour);
        }
    }
    std::vector<Round> rounds;
    std::vector<TopoDS_Face> faces;
    for (int i = 1; i <= neighbours.Extent(); i++)
    {
        Round round;
        if (!GetRound(facesOfEdges, TopoDS::Face(neighbours(i)), round))
            throw std::runtime_error("a neighbour is not a simple fillet");
        for (int j = 0; j < 2; j++) if (round.sides[j].IsSame(face)) round.planes[j].Translate(move);
        faces.push_back(round.face);
        rounds.push_back(round);
    }
    BRepAlgoAPI_Defeaturing defeaturing;
    TopoDS_Shape sharp = RemoveFaces(shape, faces, defeaturing);
    TopoDS_Face sharpFace = face;
    if (defeaturing.Modified(face).Extent() == 1) sharpFace = TopoDS::Face(defeaturing.Modified(face).First());
    //
    TopoDS_Shape pulled;
    try
    {
        pulled = PullByOffset(sharp, { sharpFace }, distance);
        Check(pulled);
        if ((GetVolume(pulled) - GetVolume(sharp)) * distance <= 0) pulled.Nullify();
    }
    catch (const Standard_Failure&) { pulled.Nullify(); }
    catch (const std::exception&) { pulled.Nullify(); }
    if (pulled.IsNull()) pulled = PullByPrism(sharp, { sharpFace }, distance);
    return MakeRounds(pulled, rounds);
}

// The hole or the body that stands free inside flat faces. Its faces are reached from the picked one without crossing
// an inner boundary of a flat face, which is where it meets the rest of the part
struct Feature
{
    std::vector<TopoDS_Face> faces;
    std::vector<TopoDS_Face> bases;
    std::vector<TopoDS_Wire> wires;
    TopoDS_Shape without, tool;
    bool isHole;
};

Feature GetFeature(const TopoDS_Shape& shape, const TopoDS_Face& picked)
{
    const char* reason = "Only a hole or a body that stands free inside a flat face can be moved.";
    FacesOfEdges facesOfEdges = GetFacesOfEdges(shape);
    std::vector<std::pair<TopoDS_Face, TopoDS_Wire>> inner;
    TopTools_IndexedMapOfShape innerEdges;
    for (TopExp_Explorer explorer(shape, TopAbs_FACE); explorer.More(); explorer.Next())
    {
        const TopoDS_Face& face = TopoDS::Face(explorer.Current());
        if (BRepAdaptor_Surface(face).GetType() != GeomAbs_Plane) continue;
        TopoDS_Wire outer = BRepTools::OuterWire(face);
        for (TopExp_Explorer wires(face, TopAbs_WIRE); wires.More(); wires.Next())
        {
            if (wires.Current().IsSame(outer)) continue;
            inner.push_back({ face, TopoDS::Wire(wires.Current()) });
            TopExp::MapShapes(wires.Current(), TopAbs_EDGE, innerEdges);
        }
    }
    TopTools_IndexedMapOfShape faces;
    faces.Add(picked);
    for (int i = 1; i <= faces.Extent(); i++)
    {
        for (TopExp_Explorer explorer(faces(i), TopAbs_EDGE); explorer.More(); explorer.Next())
        {
            if (innerEdges.Contains(explorer.Current())) continue;
            for (const TopoDS_Shape& neighbour : facesOfEdges.FindFromKey(explorer.Current())) faces.Add(neighbour);
        }
    }
    Feature feature;
    BRepBuilderAPI_Sewing sewing(Tolerance);
    for (int i = 1; i <= faces.Extent(); i++)
    {
        feature.faces.push_back(TopoDS::Face(faces(i)));
        sewing.Add(faces(i));
    }
    for (const auto& entry : inner)
    {
        bool touches = false;
        for (TopExp_Explorer explorer(entry.second, TopAbs_EDGE); explorer.More() && !touches; explorer.Next())
            for (const TopoDS_Shape& face : facesOfEdges.FindFromKey(explorer.Current()))
                touches = touches || (faces.Contains(face) && !face.IsSame(entry.first));
        // A face with an inner boundary among the faces is the rest of the part, or a body that carries another
        if (faces.Contains(entry.first)) throw std::runtime_error(reason);
        if (!touches) continue;
        feature.bases.push_back(entry.first);
        feature.wires.push_back(entry.second);
        sewing.Add(BRepBuilderAPI_MakeFace(BRepAdaptor_Surface(entry.first).Plane(), entry.second, true).Face());
    }
    if (feature.bases.empty()) throw std::runtime_error(reason);
    sewing.Perform();
    feature.tool = ToSolid(sewing.SewedShape());
    Check(feature.tool);
    //
    BRepAlgoAPI_Defeaturing defeaturing;
    feature.without = RemoveFaces(shape, feature.faces, defeaturing);
    Check(feature.without);
    feature.isHole = GetVolume(feature.without) > GetVolume(shape);
    return feature;
}

TopoDS_Shape Move(const TopoDS_Shape& shape, int id, const gp_Vec& vector)
{
    if (vector.Magnitude() < 1e-9) throw std::runtime_error("The distance is zero.");
    Feature feature = GetFeature(shape, TopoDS::Face(GetById(shape, TopAbs_FACE, id)));
    for (const TopoDS_Face& base : feature.bases)
        if (std::abs(GetOutwardNormal(base).Dot(vector)) > Tolerance)
            throw std::runtime_error("A hole or a body can only move along the face it stands on.");
    //
    gp_Trsf transform;
    transform.SetTranslation(vector);
    return Boolean(feature.without, BRepBuilderAPI_Transform(feature.tool, transform, true).Shape(), !feature.isHole);
}

void WritePoint(std::ostream& output, const gp_XYZ& p) { output << ' ' << p.X() << ' ' << p.Y() << ' ' << p.Z(); }

// round <radius> | cylinder <radius>, then for a hole or a body: feature hole|body, box <ux uy uz> <half1> <half2> when it
// is a box, and base <faceId> <center> <normal> for every face it stands on
void WriteInfo(const TopoDS_Shape& shape, int id, std::ostream& output)
{
    TopoDS_Face face = TopoDS::Face(GetById(shape, TopAbs_FACE, id));
    gp_Cylinder cylinder;
    Round round;
    if (GetCylinder(face, cylinder))
    {
        output << "axis";
        WritePoint(output, cylinder.Axis().Location().XYZ());
        WritePoint(output, cylinder.Axis().Direction().XYZ());
        output << "\n";
    }
    if (GetRound(GetFacesOfEdges(shape), face, round)) output << "round " << round.radius << "\n";
    else if (GetCylinder(face, cylinder)) output << "cylinder " << cylinder.Radius() << "\n";
    //
    try
    {
        Feature feature = GetFeature(shape, face);
        output << "feature " << (feature.isHole ? "hole" : "body") << "\n";
        TopTools_IndexedMapOfShape faces;
        TopExp::MapShapes(shape, TopAbs_FACE, faces);
        for (size_t i = 0; i < feature.bases.size(); i++)
        {
            GProp_GProps properties;
            TopoDS_Face cap = BRepBuilderAPI_MakeFace(BRepAdaptor_Surface(feature.bases[i]).Plane(), feature.wires[i],
                                                      true).Face();
            BRepGProp::SurfaceProperties(cap, properties);
            output << "base " << faces.FindIndex(feature.bases[i]);
            WritePoint(output, properties.CentreOfMass().XYZ());
            WritePoint(output, GetOutwardNormal(feature.bases[i]).XYZ());
            output << "\n";
            //
            std::vector<gp_Vec> sides;
            for (TopExp_Explorer explorer(cap, TopAbs_EDGE); explorer.More(); explorer.Next())
            {
                BRepAdaptor_Curve curve(TopoDS::Edge(explorer.Current()));
                if (curve.GetType() != GeomAbs_Line) { sides.clear(); break; }
                sides.push_back(gp_Vec(curve.Value(curve.FirstParameter()), curve.Value(curve.LastParameter())));
            }
            if (i > 0 || sides.size() != 4) continue;
            gp_Vec first = sides[0], second = sides[1];
            if (first.IsParallel(second, 1e-6)) second = sides[2];
            if (!first.IsNormal(second, 1e-6)) continue;
            output << "box";
            WritePoint(output, first.Normalized().XYZ());
            output << ' ' << first.Magnitude() / 2 << ' ' << second.Magnitude() / 2 << "\n";
        }
    }
    catch (const Standard_Failure&) { }
    catch (const std::exception&) { }
}

std::vector<gp_Pnt> GetPolyline(const TopoDS_Edge& edge)
{
    std::vector<gp_Pnt> points;
    if (BRep_Tool::Degenerated(edge)) return points;
    BRepAdaptor_Curve curve(edge);
    GCPnts_TangentialDeflection discretization(curve, 0.15, 1e10);
    for (int i = 1; i <= discretization.NbPoints(); i++) points.push_back(discretization.Value(i));
    return points;
}

// The same edge has the same ends and middle in both shapes, in one direction or the other
std::string GetKey(const TopoDS_Edge& edge)
{
    BRepAdaptor_Curve curve(edge);
    double a = curve.FirstParameter(), b = curve.LastParameter();
    auto toText = [](const gp_Pnt& p) {
        std::ostringstream text;
        text << std::llround(p.X() / Tolerance) << ',' << std::llround(p.Y() / Tolerance) << ','
             << std::llround(p.Z() / Tolerance) << ';';
        return text.str();
    };
    std::string first = toText(curve.Value(a)), last = toText(curve.Value(b));
    return std::min(first, last) + std::max(first, last) + toText(curve.Value((a + b) / 2));
}

void WriteLines(const TopoDS_Shape& shape, const TopoDS_Shape& result, std::ostream& output)
{
    std::set<std::string> known;
    TopTools_IndexedMapOfShape before, after;
    TopExp::MapShapes(shape, TopAbs_EDGE, before);
    TopExp::MapShapes(result, TopAbs_EDGE, after);
    for (int i = 1; i <= before.Extent(); i++)
        if (!BRep_Tool::Degenerated(TopoDS::Edge(before(i)))) known.insert(GetKey(TopoDS::Edge(before(i))));
    for (int i = 1; i <= after.Extent(); i++)
    {
        const TopoDS_Edge& edge = TopoDS::Edge(after(i));
        if (BRep_Tool::Degenerated(edge) || known.count(GetKey(edge)) > 0) continue;
        for (const gp_Pnt& point : GetPolyline(edge)) WritePoint(output, point.XYZ());
        output << "\n";
    }
}

TopoDS_Shape Pull(const TopoDS_Shape& shape, const std::vector<int>& ids, double distance)
{
    if (distance == 0) throw std::runtime_error("The distance is zero.");
    std::vector<TopoDS_Face> faces;
    for (int id : ids) faces.push_back(TopoDS::Face(GetById(shape, TopAbs_FACE, id)));
    //
    bool hasSmoothNeighbour = AddCylinderPieces(shape, faces);
    if (hasSmoothNeighbour && faces.size() == 1)
    {
        std::string why;
        try
        {
            TopoDS_Shape result = PullWithRounds(shape, faces[0], distance);
            std::cout << "Pulled with the fillets following." << std::endl;
            return result;
        }
        catch (const Standard_Failure& failure) { why = failure.what(); }
        catch (const std::exception& exception) { why = exception.what(); }
        std::cout << "The fillets cannot follow (" << why << ")." << std::endl;
    }
    double before = GetVolume(shape);
    std::string reason;
    try
    {
        if (hasSmoothNeighbour) throw std::runtime_error("a smooth neighbour would move too");
        TopoDS_Shape result = PullByOffset(shape, faces, distance);
        Check(result);
        // Pulled out is more material and pushed in is less
        if ((GetVolume(result) - before) * distance <= 0) throw std::runtime_error("The offset went the wrong way.");
        std::cout << "Pulled with the neighbouring faces following." << std::endl;
        return result;
    }
    catch (const Standard_Failure& failure) { reason = failure.what(); }
    catch (const std::exception& exception) { reason = exception.what(); }
    //
    std::cout << "Offset not possible (" << reason << "), extruding instead." << std::endl;
    return PullByPrism(shape, faces, distance);
}

TopoDS_Shape Fill(const TopoDS_Shape& shape, const std::vector<int>& ids)
{
    std::vector<TopoDS_Face> faces;
    for (int id : ids) faces.push_back(TopoDS::Face(GetById(shape, TopAbs_FACE, id)));
    AddCylinderPieces(shape, faces);
    //
    BRepAlgoAPI_Defeaturing defeaturing;
    return RemoveFaces(shape, faces, defeaturing);
}

void CheckSharp(const TopoDS_Shape& shape, const std::vector<int>& ids)
{
    TopTools_IndexedDataMapOfShapeListOfShape facesOfEdges;
    TopExp::MapShapesAndAncestors(shape, TopAbs_EDGE, TopAbs_FACE, facesOfEdges);
    for (int id : ids)
    {
        TopoDS_Edge edge = TopoDS::Edge(GetById(shape, TopAbs_EDGE, id));
        const TopTools_ListOfShape& faces = facesOfEdges.FindFromKey(edge);
        if (faces.Extent() != 2 || BRepLib::ContinuityOfFaces(edge, TopoDS::Face(faces.First()),
                                                              TopoDS::Face(faces.Last()), 1e-3) != GeomAbs_C0)
            throw std::runtime_error("A picked edge is already smooth; pick a sharp edge.");
    }
}

TopoDS_Shape Fillet(const TopoDS_Shape& shape, const std::vector<int>& ids, double radius)
{
    CheckSharp(shape, ids);
    BRepFilletAPI_MakeFillet fillet(shape);
    for (int id : ids) fillet.Add(radius, TopoDS::Edge(GetById(shape, TopAbs_EDGE, id)));
    fillet.Build();
    if (!fillet.IsDone()) throw std::runtime_error("The fillet does not fit; try a smaller radius.");
    return ToSolid(fillet.Shape());
}

TopoDS_Shape Chamfer(const TopoDS_Shape& shape, const std::vector<int>& ids, double distance)
{
    CheckSharp(shape, ids);
    BRepFilletAPI_MakeChamfer chamfer(shape);
    for (int id : ids) chamfer.Add(distance, TopoDS::Edge(GetById(shape, TopAbs_EDGE, id)));
    chamfer.Build();
    if (!chamfer.IsDone()) throw std::runtime_error("The chamfer does not fit; try a smaller distance.");
    return ToSolid(chamfer.Shape());
}

double GetArea(const TopoDS_Shape& shape)
{
    GProp_GProps properties;
    BRepGProp::SurfaceProperties(shape, properties);
    return properties.Mass();
}

gp_Pnt GetCenter(const TopoDS_Shape& shape)
{
    GProp_GProps properties;
    BRepGProp::SurfaceProperties(shape, properties);
    return properties.CentreOfMass();
}

double GetSize(const TopoDS_Shape& shape)
{
    Bnd_Box box;
    BRepBndLib::Add(shape, box);
    return std::sqrt(box.SquareExtent());
}

// The whole surface of the face where it can be told how far it goes, so a target need not cover the pulled face
TopoDS_Face Extend(const TopoDS_Face& face, double size)
{
    BRepAdaptor_Surface surface(face);
    if (surface.GetType() == GeomAbs_Plane)
    {
        gp_Pln plane = surface.Plane();
        plane.SetLocation(GetCenter(face));
        return BRepBuilderAPI_MakeFace(plane, -size, size, -size, size).Face();
    }
    if (surface.GetType() == GeomAbs_Cylinder)
    {
        double v = (surface.FirstVParameter() + surface.LastVParameter()) / 2;
        return BRepBuilderAPI_MakeFace(surface.Cylinder(), 0, 2 * M_PI, v - size, v + size).Face();
    }
    if (surface.GetType() == GeomAbs_Sphere) return BRepBuilderAPI_MakeFace(surface.Sphere()).Face();
    return face;
}

// Extrudes flat faces until they meet the surface of the target, which may be slanted or curved
TopoDS_Shape PullUpTo(const TopoDS_Shape& shape, const std::vector<int>& ids, const TopoDS_Face& target)
{
    TopoDS_Shape result = shape;
    for (int id : ids)
    {
        TopoDS_Face face = TopoDS::Face(GetById(shape, TopAbs_FACE, id));
        if (BRepAdaptor_Surface(face).GetType() != GeomAbs_Plane)
            throw std::runtime_error("Only a flat face can be pulled up to another one.");
        gp_Vec normal = GetOutwardNormal(face);
        gp_Vec way(GetCenter(face), GetCenter(target));
        BRepAdaptor_Surface targetSurface(target);
        if (targetSurface.GetType() == GeomAbs_Plane &&
            targetSurface.Plane().Axis().Direction().IsParallel(gp_Dir(normal), 1e-6))
        {
            double distance = way.Dot(normal);
            if (std::abs(distance) < Tolerance) throw std::runtime_error("The face is at the target already.");
            if (ids.size() == 1) return Pull(shape, { id }, distance);
        }
        double length = 2 * (GetSize(shape) + GetSize(target) + way.Magnitude());
        bool outward = way.Dot(normal) > 0;
        TopoDS_Shape prism = BRepPrimAPI_MakePrism(face, normal * (outward ? length : -length)).Shape();
        BRepAlgoAPI_Splitter splitter;
        TopTools_ListOfShape arguments, tools;
        arguments.Append(prism);
        tools.Append(Extend(target, length));
        splitter.SetArguments(arguments);
        splitter.SetTools(tools);
        splitter.Build();
        if (!splitter.IsDone() || splitter.HasErrors()) throw std::runtime_error("The faces could not be intersected.");
        // The piece that stands on the whole face reaches from it to the target
        gp_Pln plane = BRepAdaptor_Surface(face).Plane();
        double area = GetArea(face);
        TopoDS_Shape body;
        int pieces = 0;
        for (TopExp_Explorer solids(splitter.Shape(), TopAbs_SOLID); solids.More(); solids.Next())
        {
            pieces++;
            double covered = 0;
            for (TopExp_Explorer faces(solids.Current(), TopAbs_FACE); faces.More(); faces.Next())
            {
                BRepAdaptor_Surface side(TopoDS::Face(faces.Current()));
                if (side.GetType() == GeomAbs_Plane && side.Plane().Axis().IsParallel(plane.Axis(), 1e-6) &&
                    plane.Distance(GetCenter(faces.Current())) < Tolerance) covered += GetArea(faces.Current());
            }
            if (std::abs(covered - area) < 1e-4 * area) body = solids.Current();
        }
        if (pieces < 2 || body.IsNull())
            throw std::runtime_error("The target does not cover the whole face; pick a face that lies in front of it.");
        result = Boolean(result, body, outward);
    }
    return result;
}

// A set of faces to be removed together: a round hole with its steps and bottom, or fillets that run into each other
struct Small
{
    bool isHole;
    double size;
    TopTools_IndexedMapOfShape faces;
};

bool IsRoundEdgeOf(const TopoDS_Edge& edge, const gp_Ax1& axis)
{
    BRepAdaptor_Curve curve(edge);
    gp_Lin line(axis);
    gp_Pnt first = curve.Value(curve.FirstParameter());
    double radius = line.Distance(first);
    for (int i = 1; i <= 4; i++)
    {
        gp_Pnt point = curve.Value(curve.FirstParameter() + (curve.LastParameter() - curve.FirstParameter()) * i / 4.7);
        if (std::abs(line.Distance(point) - radius) > SplineTolerance) return false;
        if (std::abs(gp_Vec(first, point).Dot(gp_Vec(axis.Direction()))) > SplineTolerance) return false;
    }
    return true;
}

// The angle the face covers around its axis, positive when the material lies outside of it as around a hole
double GetHoleAngle(const TopoDS_Face& face, const gp_Cylinder& cylinder)
{
    double u1, u2, v1, v2;
    BRepTools::UVBounds(face, u1, u2, v1, v2);
    BRepAdaptor_Surface surface(face);
    gp_Pnt point;
    gp_Vec du, dv;
    surface.D1((u1 + u2) / 2, (v1 + v2) / 2, point, du, dv);
    gp_Vec normal = du.Crossed(dv);
    if (face.Orientation() == TopAbs_REVERSED) normal.Reverse();
    gp_Lin axis(cylinder.Axis());
    gp_Vec outward(gp_Pnt(axis.Location().Translated(gp_Vec(axis.Direction()) *
                                                    gp_Vec(axis.Location(), point).Dot(gp_Vec(axis.Direction())))), point);
    double height = 0;
    for (TopExp_Explorer explorer(face, TopAbs_VERTEX); explorer.More(); explorer.Next())
        for (TopExp_Explorer other(face, TopAbs_VERTEX); other.More(); other.Next())
            height = std::max(height, std::abs(gp_Vec(BRep_Tool::Pnt(TopoDS::Vertex(explorer.Current())),
                                                     BRep_Tool::Pnt(TopoDS::Vertex(other.Current()))).
                                               Dot(gp_Vec(axis.Direction()))));
    double angle = height > 0 ? GetArea(face) / (cylinder.Radius() * height) : 0;
    return normal.Dot(outward) < 0 ? angle : -angle;
}

std::vector<Small> FindSmall(const TopoDS_Shape& shape)
{
    std::vector<Small> found;
    FacesOfEdges facesOfEdges = GetFacesOfEdges(shape);
    TopTools_IndexedMapOfShape faces, used;
    TopExp::MapShapes(shape, TopAbs_FACE, faces);
    auto forEachNeighbour = [&](const TopoDS_Shape& face, const std::function<void(const TopoDS_Edge&, const TopoDS_Face&)>& action) {
        for (TopExp_Explorer explorer(face, TopAbs_EDGE); explorer.More(); explorer.Next())
        {
            const TopoDS_Edge& edge = TopoDS::Edge(explorer.Current());
            if (BRep_Tool::Degenerated(edge)) continue;
            for (const TopoDS_Shape& neighbour : facesOfEdges.FindFromKey(edge))
                if (!neighbour.IsSame(face)) action(edge, TopoDS::Face(neighbour));
        }
    };
    // Holes: the pieces of a cylinder that close around its axis, and what continues them along it
    for (int i = 1; i <= faces.Extent(); i++)
    {
        TopoDS_Face face = TopoDS::Face(faces(i));
        gp_Cylinder cylinder;
        if (used.Contains(face) || !GetCylinder(face, cylinder)) continue;
        Small hole;
        hole.isHole = true;
        hole.size = 0;
        hole.faces.Add(face);
        bool isHole = true;
        for (int j = 1; j <= hole.faces.Extent() && isHole; j++)
        {
            TopoDS_Face current = TopoDS::Face(hole.faces(j));
            forEachNeighbour(current, [&](const TopoDS_Edge& edge, const TopoDS_Face& other) {
                if (hole.faces.Contains(other)) return;
                BRepAdaptor_Surface surface(other);
                gp_Cylinder next;
                if (surface.GetType() == GeomAbs_Plane)
                {
                    // The bottom or a step has only round edges about the axis; the face the hole opens on has others
                    if (!surface.Plane().Axis().IsParallel(cylinder.Axis(), 1e-3)) return;
                    for (TopExp_Explorer edges(other, TopAbs_EDGE); edges.More(); edges.Next())
                    {
                        const TopoDS_Edge& own = TopoDS::Edge(edges.Current());
                        // The seam a divided step has runs through or towards the axis
                        BRepAdaptor_Curve curve(own);
                        bool isSeam = curve.GetType() == GeomAbs_Line &&
                                      gp_Lin(cylinder.Axis()).Distance(curve.Line()) < SplineTolerance;
                        if (!isSeam && !IsRoundEdgeOf(own, cylinder.Axis())) return;
                    }
                    // A collar around the opening is a part of the outside: its outer edge belongs to no hole
                    bool isInside = true;
                    double widest = 0;
                    TopoDS_Face atWidest;
                    forEachNeighbour(other, [&](const TopoDS_Edge& own, const TopoDS_Face& beside) {
                        BRepAdaptor_Curve curve(own);
                        double radius = gp_Lin(cylinder.Axis()).Distance(curve.Value(curve.FirstParameter()));
                        if (curve.GetType() != GeomAbs_Line && radius > widest) { widest = radius; atWidest = beside; }
                    });
                    gp_Cylinder outer;
                    if (atWidest.IsNull()) isInside = false;
                    else if (GetCylinder(atWidest, outer)) isInside = GetHoleAngle(atWidest, outer) > 0;
                    else isInside = BRepAdaptor_Surface(atWidest).GetType() == GeomAbs_Cone;
                    if (isInside) hole.faces.Add(other);
                }
                else if (surface.GetType() == GeomAbs_Cone)
                {
                    if (IsCoaxial(surface.Cone().Axis(), cylinder.Axis())) hole.faces.Add(other);
                }
                else if (GetCylinder(other, next) && IsCoaxial(next.Axis(), cylinder.Axis()) &&
                         GetHoleAngle(other, next) > 0) hole.faces.Add(other);
            });
        }
        double angle = 0;
        for (int j = 1; j <= hole.faces.Extent(); j++)
        {
            gp_Cylinder own;
            if (!GetCylinder(TopoDS::Face(hole.faces(j)), own)) continue;
            double part = GetHoleAngle(TopoDS::Face(hole.faces(j)), own);
            if (part < 0) isHole = false;
            if (std::abs(own.Radius() - cylinder.Radius()) < SplineTolerance) angle += part;
            hole.size = std::max(hole.size, 2 * own.Radius());
        }
        // Another hole may cut a piece out of the wall
        if (!isHole || angle < 1.6 * M_PI) continue;
        for (int j = 1; j <= hole.faces.Extent(); j++) used.Add(hole.faces(j));
        found.push_back(hole);
    }
    // Fillets: smooth to a face on both sides, and joined to the fillets of the same radius they run into
    auto getRadius = [&](const TopoDS_Face& face) {
        BRepAdaptor_Surface surface(face);
        gp_Cylinder cylinder;
        double radius = 0, limit = 1.05 * M_PI;
        if (GetCylinder(face, cylinder))
        {
            radius = cylinder.Radius();
            if (std::abs(GetHoleAngle(face, cylinder)) > limit) return 0.0;
        }
        else if (surface.GetType() == GeomAbs_Torus) radius = surface.Torus().MinorRadius();
        else if (surface.GetType() == GeomAbs_Sphere) radius = surface.Sphere().Radius();
        else return 0.0;
        TopTools_IndexedMapOfShape sides;
        forEachNeighbour(face, [&](const TopoDS_Edge& edge, const TopoDS_Face& other) {
            if (!IsSameCylinder(face, other) && BRepLib::ContinuityOfFaces(edge, face, other, 1e-3) != GeomAbs_C0) sides.Add(other);
        });
        return sides.Extent() >= 2 ? radius : 0.0;
    };
    std::vector<double> radii(faces.Extent() + 1, 0.0);
    for (int i = 1; i <= faces.Extent(); i++) if (!used.Contains(faces(i))) radii[i] = getRadius(TopoDS::Face(faces(i)));
    for (int i = 1; i <= faces.Extent(); i++)
    {
        if (radii[i] <= 0 || used.Contains(faces(i))) continue;
        Small round;
        round.isHole = false;
        round.size = radii[i];
        round.faces.Add(faces(i));
        for (int j = 1; j <= round.faces.Extent(); j++)
        {
            forEachNeighbour(round.faces(j), [&](const TopoDS_Edge&, const TopoDS_Face& other) {
                double radius = radii[faces.FindIndex(other)];
                if (radius > 0 && std::abs(radius - round.size) < SplineTolerance) round.faces.Add(other);
            });
        }
        // A slot end is a half cylinder between two flat sides and is no fillet to be taken off
        bool isSlot = false;
        for (int j = 1; j <= round.faces.Extent(); j++)
        {
            gp_Cylinder cylinder;
            double angle = 0;
            if (!GetCylinder(TopoDS::Face(round.faces(j)), cylinder)) continue;
            for (int k = 1; k <= round.faces.Extent(); k++)
                if (IsSameCylinder(TopoDS::Face(round.faces(j)), TopoDS::Face(round.faces(k))))
                    angle += std::abs(GetHoleAngle(TopoDS::Face(round.faces(k)), cylinder));
            isSlot = isSlot || angle > 0.95 * M_PI;
        }
        for (int j = 1; j <= round.faces.Extent(); j++) used.Add(round.faces(j));
        if (!isSlot) found.push_back(round);
    }
    return found;
}

// Everything at once is the fastest and the only way for fillets that meet; otherwise one connected group after another
TopoDS_Shape Clean(const TopoDS_Shape& shape, const std::vector<int>& ids, std::string& report)
{
    TopTools_IndexedMapOfShape picked;
    for (int id : ids) picked.Add(GetById(shape, TopAbs_FACE, id));
    FacesOfEdges facesOfEdges = GetFacesOfEdges(shape);
    std::vector<std::vector<TopoDS_Shape>> groups;
    TopTools_IndexedMapOfShape used;
    for (int i = 1; i <= picked.Extent(); i++)
    {
        if (used.Contains(picked(i))) continue;
        TopTools_IndexedMapOfShape group;
        group.Add(picked(i));
        for (int j = 1; j <= group.Extent(); j++)
            for (TopExp_Explorer explorer(group(j), TopAbs_EDGE); explorer.More(); explorer.Next())
                for (const TopoDS_Shape& neighbour : facesOfEdges.FindFromKey(explorer.Current()))
                    if (picked.Contains(neighbour)) group.Add(neighbour);
        groups.push_back({});
        for (int j = 1; j <= group.Extent(); j++) { groups.back().push_back(group(j)); used.Add(group(j)); }
    }
    auto remove = [](const TopoDS_Shape& from, const std::vector<TopoDS_Shape>& shapes, BRepAlgoAPI_Defeaturing& defeaturing) {
        std::vector<TopoDS_Face> faces;
        for (const TopoDS_Shape& face : shapes) faces.push_back(TopoDS::Face(face));
        TopoDS_Shape result = RemoveFaces(from, faces, defeaturing);
        Check(result);
        if (CountShapes(result, TopAbs_FACE) > CountShapes(from, TopAbs_FACE) - (int)faces.size())
            throw std::runtime_error("Some of the faces could not be removed.");
        return result;
    };
    std::string total = std::to_string(groups.size());
    try
    {
        std::vector<TopoDS_Shape> all;
        for (const auto& group : groups) all.insert(all.end(), group.begin(), group.end());
        BRepAlgoAPI_Defeaturing defeaturing;
        TopoDS_Shape result = remove(shape, all, defeaturing);
        report = "Removed " + total + " of " + total;
        return result;
    }
    catch (const Standard_Failure&) { }
    catch (const std::exception&) { }
    //
    TopoDS_Shape result = shape;
    int removed = 0;
    for (size_t i = 0; i < groups.size(); i++)
    {
        try
        {
            BRepAlgoAPI_Defeaturing defeaturing;
            TopoDS_Shape next = remove(result, groups[i], defeaturing);
            // The faces of the groups that follow may have been changed by the closing of this one
            std::vector<std::vector<TopoDS_Shape>> moved = groups;
            for (size_t j = i + 1; j < groups.size(); j++)
            {
                moved[j].clear();
                for (const TopoDS_Shape& face : groups[j])
                {
                    if (defeaturing.IsDeleted(face)) continue;
                    if (defeaturing.Modified(face).IsEmpty()) moved[j].push_back(face);
                    else for (const TopoDS_Shape& other : defeaturing.Modified(face)) moved[j].push_back(other);
                }
            }
            groups = moved;
            result = next;
            removed++;
        }
        catch (const Standard_Failure&) { }
        catch (const std::exception&) { }
    }
    if (removed == 0) throw std::runtime_error("None of them could be removed: the faces around them cannot close the gaps.");
    report = "Removed " + std::to_string(removed) + " of " + total;
    return result;
}

bool IsOnFace(const TopoDS_Face& face, const gp_Pnt& point)
{
    if (BRepAdaptor_Surface(face).Plane().Distance(point) > Tolerance) return false;
    TopAbs_State state = BRepClass_FaceClassifier(face, point, Tolerance).State();
    return state == TopAbs_IN || state == TopAbs_ON;
}

// Points spread over the face, for a flat face
std::vector<gp_Pnt> GetPointsInside(const TopoDS_Face& face)
{
    std::vector<gp_Pnt> points;
    double u1, u2, v1, v2;
    BRepTools::UVBounds(face, u1, u2, v1, v2);
    BRepAdaptor_Surface surface(face);
    for (int count = 9; count < 80 && points.size() < 5; count = 3 * count)
    {
        points.clear();
        for (int i = 0; i < count; i++)
            for (int j = 0; j < count; j++)
            {
                gp_Pnt2d uv(u1 + (u2 - u1) * (i + 0.5) / count, v1 + (v2 - v1) * (j + 0.5) / count);
                if (BRepClass_FaceClassifier(face, uv, 1e-9).State() == TopAbs_IN) points.push_back(surface.Value(uv.X(), uv.Y()));
            }
    }
    return points;
}

// Two sides of a wall: flat faces or cylinders about one axis with the material between them
struct Wall { std::vector<TopoDS_Face> first, second; double thickness, area; };

struct Side { std::vector<TopoDS_Face> faces; gp_Pln plane; gp_Vec normal; double area; };

std::vector<Side> GetFlatSides(const TopoDS_Shape& shape)
{
    std::vector<Side> sides;
    TopTools_IndexedMapOfShape faces;
    TopExp::MapShapes(shape, TopAbs_FACE, faces);
    for (int i = 1; i <= faces.Extent(); i++)
    {
        TopoDS_Face face = TopoDS::Face(faces(i));
        BRepAdaptor_Surface surface(face);
        if (surface.GetType() != GeomAbs_Plane) continue;
        gp_Vec normal = GetOutwardNormal(face);
        Side* same = nullptr;
        for (Side& side : sides) if (IsSamePlane(side.plane, surface.Plane()) && side.normal.Dot(normal) > 0) same = &side;
        if (same == nullptr) { sides.push_back({ {}, surface.Plane(), normal, 0 }); same = &sides.back(); }
        same->faces.push_back(face);
        same->area += GetArea(face);
    }
    return sides;
}

// A sheet of one thickness: all that lies on one side of it, moved by half of the thickness
TopoDS_Shape GetMiddleOfSheet(const TopoDS_Shape& shape, double volume, double& thickness)
{
    TopTools_IndexedMapOfShape faces;
    TopExp::MapShapes(shape, TopAbs_FACE, faces);
    struct Pair { int first, second; double thickness, area; };
    std::vector<Pair> pairs;
    for (int i = 1; i <= faces.Extent(); i++)
    {
        for (int j = i + 1; j <= faces.Extent(); j++)
        {
            TopoDS_Face a = TopoDS::Face(faces(i)), b = TopoDS::Face(faces(j));
            BRepAdaptor_Surface first(a), second(b);
            gp_Cylinder c, d;
            if (first.GetType() == GeomAbs_Plane && second.GetType() == GeomAbs_Plane)
            {
                gp_Vec n = GetOutwardNormal(a);
                if (n.Dot(GetOutwardNormal(b)) > -1 + 1e-9) continue;
                double t = -gp_Vec(first.Plane().Location(), second.Plane().Location()).Dot(n);
                if (t < Tolerance || t > 0.6 * std::sqrt(std::min(GetArea(a), GetArea(b)))) continue;
                // Opposite each other, not only parallel
                bool opposite = false;
                const bool isSmaller = GetArea(a) < GetArea(b);
                for (const gp_Pnt& point : GetPointsInside(isSmaller ? a : b))
                    opposite = opposite || IsOnFace(isSmaller ? b : a, point.Translated(n * (isSmaller ? -t : t)));
                if (opposite) pairs.push_back({ i, j, t, std::min(GetArea(a), GetArea(b)) });
            }
            else if (GetCylinder(a, c) && GetCylinder(b, d) && IsCoaxial(c.Axis(), d.Axis()))
            {
                // The larger one bulges out of the material and the smaller one is hollow
                bool isFirstOuter = c.Radius() > d.Radius();
                if (GetHoleAngle(isFirstOuter ? a : b, isFirstOuter ? c : d) > 0 ||
                    GetHoleAngle(isFirstOuter ? b : a, isFirstOuter ? d : c) < 0) continue;
                double t = std::abs(c.Radius() - d.Radius());
                if (t > Tolerance) pairs.push_back({ i, j, t, std::min(GetArea(a), GetArea(b)) });
            }
        }
    }
    // The thickness most of the volume has
    thickness = 0;
    double best = 0;
    for (const Pair& pair : pairs)
    {
        double sum = 0;
        for (const Pair& other : pairs) if (std::abs(other.thickness - pair.thickness) < SplineTolerance) sum += other.area;
        if (sum > best * 1.001 || (sum > best * 0.999 && pair.thickness < thickness)) { best = sum; thickness = pair.thickness; }
    }
    if (thickness == 0) throw std::runtime_error("no two sides of a wall were found");
    TopTools_IndexedMapOfShape walls;
    for (const Pair& pair : pairs)
    {
        if (std::abs(pair.thickness - thickness) > SplineTolerance) continue;
        walls.Add(faces(pair.first));
        walls.Add(faces(pair.second));
    }
    FacesOfEdges facesOfEdges = GetFacesOfEdges(shape);
    std::string reason = "the sides of the wall are not connected";
    TopTools_IndexedMapOfShape used;
    for (int i = 1; i <= walls.Extent(); i++)
    {
        if (used.Contains(walls(i))) continue;
        TopTools_IndexedMapOfShape side;
        side.Add(walls(i));
        for (int j = 1; j <= side.Extent(); j++)
            for (TopExp_Explorer explorer(side(j), TopAbs_EDGE); explorer.More(); explorer.Next())
                for (const TopoDS_Shape& neighbour : facesOfEdges.FindFromKey(explorer.Current()))
                    if (walls.Contains(neighbour)) side.Add(neighbour);
        BRep_Builder builder;
        TopoDS_Shell shell;
        builder.MakeShell(shell);
        for (int j = 1; j <= side.Extent(); j++) { builder.Add(shell, side(j)); used.Add(side(j)); }
        try
        {
            BRepOffset_MakeOffset offset;
            offset.Initialize(shell, -thickness / 2, Tolerance, BRepOffset_Skin, false, false, GeomAbs_Intersection);
            offset.MakeOffsetShape();
            if (!offset.IsDone()) continue;
            TopoDS_Shape middle = Unify(offset.Shape());
            if (!BRepCheck_Analyzer(middle).IsValid()) { reason = "the moved side is not valid"; continue; }
            if (std::abs(GetArea(middle) * thickness - volume) < 0.05 * volume) return middle;
            reason = "the wall is not of one thickness";
        }
        catch (const Standard_Failure& failure) { reason = failure.what(); }
    }
    throw std::runtime_error(reason);
}

// Flat walls of any thickness that may meet as in a T or an I: the solid cut in the middle of each wall, and the cuts
// trimmed where they meet
TopoDS_Shape GetMiddleOfWalls(const TopoDS_Shape& shape, double volume, std::set<double>& thicknesses)
{
    std::vector<Side> sides = GetFlatSides(shape);
    struct Middle { size_t first, second; double thickness; TopoDS_Shape cut; };
    std::vector<Middle> middles;
    double size = 2 * GetSize(shape);
    gp_Pnt center = GetCenter(shape);
    for (size_t i = 0; i < sides.size(); i++)
    {
        for (size_t j = i + 1; j < sides.size(); j++)
        {
            if (sides[i].normal.Dot(sides[j].normal) > -1 + 1e-9) continue;
            double t = -gp_Vec(sides[i].plane.Location(), sides[j].plane.Location()).Dot(sides[i].normal);
            // A wall is much wider than it is thick
            if (t < Tolerance || t > 0.6 * std::sqrt(std::min(sides[i].area, sides[j].area))) continue;
            middles.push_back({ i, j, t, TopoDS_Shape() });
        }
    }
    std::sort(middles.begin(), middles.end(), [](const Middle& a, const Middle& b) { return a.thickness < b.thickness; });
    if (middles.size() > 200) throw std::runtime_error("The part has too many walls.");
    //
    auto isBetween = [&](const Middle& middle, const gp_Pnt& point) {
        gp_Vec half = sides[middle.first].normal * (middle.thickness / 2);
        bool first = false, second = false;
        for (const TopoDS_Face& face : sides[middle.first].faces) first = first || IsOnFace(face, point.Translated(half));
        for (const TopoDS_Face& face : sides[middle.second].faces) second = second || IsOnFace(face, point.Translated(-half));
        return first && second;
    };
    auto getShareBetween = [&](const Middle& middle, const TopoDS_Face& face) {
        std::vector<gp_Pnt> points = GetPointsInside(face);
        int count = 0;
        for (const gp_Pnt& point : points) if (isBetween(middle, point)) count++;
        return points.empty() ? 0.0 : (double)count / points.size();
    };
    // From the thinnest on, as long as a wall is not already a part of the walls before it, seen from its edge
    std::vector<Middle> kept;
    for (Middle& middle : middles)
    {
        gp_Pln plane = sides[middle.first].plane;
        plane.Translate(sides[middle.first].normal * (-middle.thickness / 2));
        plane.SetLocation(center.Translated(gp_Vec(plane.Axis().Direction()) *
                                            gp_Vec(center, plane.Location()).Dot(gp_Vec(plane.Axis().Direction()))));
        BRepAlgoAPI_Common common(shape, BRepBuilderAPI_MakeFace(plane, -size, size, -size, size).Face());
        if (!common.IsDone() || common.HasErrors()) continue;
        middle.cut = common.Shape();
        int points = 0, covered = 0;
        for (TopExp_Explorer faces(middle.cut, TopAbs_FACE); faces.More(); faces.Next())
        {
            for (const gp_Pnt& point : GetPointsInside(TopoDS::Face(faces.Current())))
            {
                if (!isBetween(middle, point)) continue;
                points++;
                for (const Middle& other : kept)
                {
                    gp_Vec normal = sides[other.first].normal;
                    double distance = gp_Vec(point, sides[other.first].plane.Location()).Dot(normal) - other.thickness / 2;
                    if (std::abs(distance) < other.thickness / 2 && isBetween(other, point.Translated(normal * distance)))
                    { covered++; break; }
                }
            }
        }
        if (points > 0 && covered < 0.5 * points) kept.push_back(middle);
    }
    if (kept.empty()) throw std::runtime_error("The part has no thin walls.");
    //
    BRep_Builder builder;
    TopoDS_Compound result;
    builder.MakeCompound(result);
    double sum = 0;
    BRepAlgoAPI_BuilderAlgo fuse;
    TopTools_ListOfShape arguments;
    for (const Middle& middle : kept) arguments.Append(middle.cut);
    TopoDS_Shape fused = kept[0].cut;
    if (kept.size() > 1)
    {
        fuse.SetArguments(arguments);
        fuse.Build();
        if (!fuse.IsDone() || fuse.HasErrors()) throw std::runtime_error("The walls could not be trimmed where they meet.");
        fused = fuse.Shape();
    }
    std::vector<TopoDS_Face> pieces;
    for (TopExp_Explorer faces(fused, TopAbs_FACE); faces.More(); faces.Next())
    {
        const TopoDS_Face& face = TopoDS::Face(faces.Current());
        gp_Pln plane = BRepAdaptor_Surface(face).Plane();
        for (const Middle& middle : kept)
        {
            gp_Pln own = sides[middle.first].plane;
            own.Translate(sides[middle.first].normal * (-middle.thickness / 2));
            if (!IsSamePlane(own, plane) || getShareBetween(middle, face) < 0.5) continue;
            pieces.push_back(face);
            thicknesses.insert(std::round(middle.thickness * 1000) / 1000);
            sum += GetArea(face) * middle.thickness;
            break;
        }
    }
    if (pieces.empty() || std::abs(sum - volume) > 0.25 * volume)
        throw std::runtime_error("The part is not made of thin walls, so it has no midsurface.");
    // Faces that share an edge are one shell
    TopTools_IndexedMapOfShape used;
    TopoDS_Compound all;
    builder.MakeCompound(all);
    for (const TopoDS_Face& face : pieces) builder.Add(all, face);
    FacesOfEdges facesOfEdges = GetFacesOfEdges(all);
    for (const TopoDS_Face& face : pieces)
    {
        if (used.Contains(face)) continue;
        TopTools_IndexedMapOfShape connected;
        connected.Add(face);
        for (int i = 1; i <= connected.Extent(); i++)
            for (TopExp_Explorer explorer(connected(i), TopAbs_EDGE); explorer.More(); explorer.Next())
                for (const TopoDS_Shape& neighbour : facesOfEdges.FindFromKey(explorer.Current())) connected.Add(neighbour);
        TopoDS_Shell shell;
        builder.MakeShell(shell);
        for (int i = 1; i <= connected.Extent(); i++) { builder.Add(shell, connected(i)); used.Add(connected(i)); }
        builder.Add(result, shell);
    }
    return Unify(result);
}

TopoDS_Shape GetMidsurface(const TopoDS_Shape& shape, std::string& report)
{
    double volume = GetVolume(shape), thickness = 0;
    std::set<double> thicknesses;
    TopoDS_Shape middle;
    try
    {
        middle = GetMiddleOfSheet(shape, volume, thickness);
        thicknesses.insert(std::round(thickness * 1000) / 1000);
    }
    catch (const Standard_Failure& failure) { std::cout << "Not one sheet (" << failure.what() << ")." << std::endl; }
    catch (const std::exception& exception) { std::cout << "Not one sheet (" << exception.what() << ")." << std::endl; }
    if (middle.IsNull()) middle = GetMiddleOfWalls(shape, volume, thicknesses);
    if (!BRepCheck_Analyzer(middle).IsValid()) throw std::runtime_error("The midsurface is not valid.");
    std::ostringstream text;
    text << "Thickness";
    for (double value : thicknesses) text << (value == *thicknesses.begin() ? " " : ", ") << value;
    report = text.str();
    return middle;
}

double ToPositive(double value, const char* name)
{
    if (!(value > 0)) throw std::runtime_error(std::string(name) + " must be larger than zero.");
    return value;
}

std::string ToUtf8(const wchar_t* text)
{
    int length = WideCharToMultiByte(CP_UTF8, 0, text, -1, nullptr, 0, nullptr, nullptr);
    std::string result(length > 0 ? length - 1 : 0, '\0');
    if (length > 1) WideCharToMultiByte(CP_UTF8, 0, text, -1, &result[0], length, nullptr, nullptr);
    return result;
}

int Run(int argc, wchar_t** argv)
{
    if (argc < 5) throw std::runtime_error("Usage: cadEdit <operation> <in> <out> <arguments>");
    std::string operation = ToUtf8(argv[1]);
    std::vector<std::string> arguments;
    for (int i = 4; i < argc; i++) arguments.push_back(ToUtf8(argv[i]));
    //
    TopoDS_Shape shape;
    {
        std::ifstream input(argv[2], std::ios::binary);
        BRep_Builder builder;
        if (input) BRepTools::Read(shape, input, builder);
    }
    if (shape.IsNull()) throw std::runtime_error("The geometry could not be read.");
    if (operation != "INFO" && operation != "LIST" && CountShapes(shape, TopAbs_SOLID) != 1) throw std::runtime_error("The part must be a single solid.");
    //
    std::string outputName = ToUtf8(argv[3]);
    bool isPreview = outputName.size() > 6 && outputName.compare(outputName.size() - 6, 6, ".lines") == 0;
    if (operation == "INFO")
    {
        std::ofstream output(argv[3], std::ios::binary);
        output.precision(12);
        WriteInfo(shape, std::stoi(arguments.at(1)), output);
        return 0;
    }
    //
    if (operation == "LIST")
    {
        TopTools_IndexedMapOfShape faces, edges;
        TopExp::MapShapes(shape, TopAbs_FACE, faces);
        TopExp::MapShapes(shape, TopAbs_EDGE, edges);
        for (int i = 1; i <= faces.Extent(); i++)
        {
            gp_Pnt c = GetCenter(faces(i));
            std::cout << "face " << i << ' ' << BRepAdaptor_Surface(TopoDS::Face(faces(i))).GetType() << ' ' << c.X() << ' '
                      << c.Y() << ' ' << c.Z() << ' ' << GetArea(faces(i)) << "\n";
        }
        for (int i = 1; i <= edges.Extent(); i++)
        {
            if (BRep_Tool::Degenerated(TopoDS::Edge(edges(i)))) continue;
            BRepAdaptor_Curve curve(TopoDS::Edge(edges(i)));
            gp_Pnt c = curve.Value((curve.FirstParameter() + curve.LastParameter()) / 2);
            std::cout << "edge " << i << ' ' << curve.GetType() << ' ' << c.X() << ' ' << c.Y() << ' ' << c.Z() << " 0\n";
        }
        return 0;
    }
    if (operation == "FIND")
    {
        std::ofstream output(argv[3], std::ios::binary);
        output.precision(12);
        TopTools_IndexedMapOfShape faces;
        TopExp::MapShapes(shape, TopAbs_FACE, faces);
        for (const Small& item : FindSmall(shape))
        {
            output << (item.isHole ? "hole " : "round ") << item.size;
            for (int i = 1; i <= item.faces.Extent(); i++) output << ' ' << faces.FindIndex(item.faces(i));
            output << "\n";
        }
        return 0;
    }
    //
    std::string report;
    int faces = CountShapes(shape, TopAbs_FACE);
    double volume = GetVolume(shape);
    TopoDS_Shape result;
    if (operation == "PULL" || operation == "FILL" || operation == "ROUND" || operation == "FILLET" || operation == "CHAMFER" ||
        operation == "CLEAN")
    {
        double value = std::stod(arguments[0]);
        std::vector<int> ids;
        for (size_t i = 1; i < arguments.size(); i++) ids.push_back(std::stoi(arguments[i]));
        if (ids.empty()) throw std::runtime_error("Nothing is selected.");
        //
        if (operation == "PULL") result = Pull(shape, ids, value);
        else if (operation == "FILL") result = Fill(shape, ids);
        else if (operation == "CLEAN") result = Clean(shape, ids, report);
        else if (operation == "ROUND") result = ChangeRounds(shape, ids, ToPositive(value, "The radius"));
        else if (operation == "FILLET") result = Fillet(shape, ids, ToPositive(value, "The radius"));
        else result = Chamfer(shape, ids, ToPositive(value, "The distance"));
    }
    else if (operation == "MOVE")
    {
        if (arguments.size() != 4) throw std::runtime_error("Pick one face of the hole or the body.");
        result = Move(shape, std::stoi(arguments[3]),
                      gp_Vec(std::stod(arguments[0]), std::stod(arguments[1]), std::stod(arguments[2])));
    }
    else if (operation == "UPTO")
    {
        if (arguments.size() < 3) throw std::runtime_error("Wrong number of arguments.");
        TopoDS_Shape other;
        std::ifstream input(argv[4], std::ios::binary);
        BRep_Builder builder;
        if (input) BRepTools::Read(other, input, builder);
        if (other.IsNull()) throw std::runtime_error("The target could not be read.");
        std::vector<int> ids;
        for (size_t i = 2; i < arguments.size(); i++) ids.push_back(std::stoi(arguments[i]));
        result = PullUpTo(shape, ids, TopoDS::Face(GetById(other, TopAbs_FACE, std::stoi(arguments[1]))));
    }
    else if (operation == "MIDSURFACE") result = GetMidsurface(shape, report);
    else if (operation == "BOX" || operation == "CYLINDER")
    {
        bool isBox = operation == "BOX";
        if (arguments.size() != (isBox ? 13 : 9)) throw std::runtime_error("Wrong number of arguments.");
        if (arguments[0] != "FUSE" && arguments[0] != "CUT") throw std::runtime_error("FUSE or CUT is expected.");
        std::vector<double> v;
        for (size_t i = 1; i < arguments.size(); i++) v.push_back(std::stod(arguments[i]));
        //
        TopoDS_Shape tool;
        gp_Ax2 axes(gp_Pnt(v[0], v[1], v[2]), gp_Dir(v[3], v[4], v[5]));
        if (isBox)
        {
            axes = gp_Ax2(axes.Location(), axes.Direction(), gp_Dir(v[6], v[7], v[8]));
            double size1 = ToPositive(v[9], "The size"), size2 = ToPositive(v[10], "The size");
            axes.Translate(gp_Vec(axes.XDirection()) * (-size1 / 2) + gp_Vec(axes.YDirection()) * (-size2 / 2));
            tool = BRepPrimAPI_MakeBox(axes, size1, size2, ToPositive(v[11], "The height")).Shape();
        }
        else tool = BRepPrimAPI_MakeCylinder(axes, ToPositive(v[6], "The radius"), ToPositive(v[7], "The height")).Shape();
        result = Boolean(shape, tool, arguments[0] == "FUSE");
    }
    else throw std::runtime_error("Unknown operation " + operation + ".");
    //
    if (operation != "MIDSURFACE") Check(result);
    {
        std::ofstream output(argv[3], std::ios::binary);
        output.precision(12);
        if (isPreview && !report.empty()) output << "# " << report << "\n";
        if (isPreview) WriteLines(shape, result, output);
        else BRepTools::Write(result, output);
        output.flush();
        if (!output) throw std::runtime_error("The result could not be written.");
    }
    if (!report.empty()) std::cout << report << std::endl;
    if (operation != "MIDSURFACE") std::cout << "Faces: " << faces << " -> " << CountShapes(result, TopAbs_FACE) << ", volume: " << volume << " -> "
              << GetVolume(result) << std::endl;
    return 0;
}
}

int wmain(int argc, wchar_t** argv)
{
    std::cout.precision(10);
    try { return Run(argc, argv); }
    catch (const Standard_Failure& failure) { std::cout << "Error: " << failure.what() << std::endl; }
    catch (const std::exception& exception) { std::cout << "Error: " << exception.what() << std::endl; }
    return 1;
}
