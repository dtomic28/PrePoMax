// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using CaeGlobals;
using System;

namespace CaeMesh
{
    [PmxType(2174)]
    public enum CadEditOperationEnum
    {
        Pull,
        Fill,
        Fillet,
        Chamfer,
        Round,
        Move,
        AddBox,
        CutBox,
        AddCylinder,
        CutCylinder,
        PullTo,
        Clean,
        Midsurface
    }

    // One direct modelling step on a solid CAD part. The box and the cylinder work on the part named, standing on the
    // origin along the axis, and the midsurface is made of the part named; all the others work on the picked faces
    // or edges. Round gives a fillet another radius, PullTo pulls up to the target face and Clean removes groups of faces
    [PmxType(2173)]
    public class CadEdit
    {
        // Variables
        [PmxKey(0)] private CadEditOperationEnum _operation;
        [PmxKey(1)] private int[] _creationIds;
        [PmxKey(2)] private Selection _creationData;
        [PmxKey(3)] private double _value;
        [PmxKey(4)] private string _partName;
        [PmxKey(5)] private double[] _origin;
        [PmxKey(6)] private double[] _axis;
        [PmxKey(7)] private double _sizeX;
        [PmxKey(8)] private double _sizeY;
        [PmxKey(9)] private double _height;
        [PmxKey(10)] private double[] _xDirection;
        [PmxKey(11)] private double[] _vector;
        [PmxKey(12)] private int[] _targetIds;
        [PmxKey(13)] private Selection _targetData;


        // Properties
        public CadEditOperationEnum Operation { get { return _operation; } set { _operation = value; } }
        public int[] CreationIds { get { return _creationIds; } set { _creationIds = value; } }
        public Selection CreationData { get { return _creationData; } set { _creationData = value; } }
        // The distance of a pull or a chamfer and the radius of a fillet or a cylinder
        public double Value { get { return _value; } set { _value = value; } }
        public string PartName { get { return _partName; } set { _partName = value; } }
        public double[] Origin { get { return _origin; } set { _origin = value; } }
        public double[] Axis { get { return _axis; } set { _axis = value; } }
        // The direction of the first side of a box
        public double[] XDirection { get { return _xDirection; } set { _xDirection = value; } }
        // The way a hole or a body is moved
        public double[] Vector { get { return _vector; } set { _vector = value; } }
        // The face to pull up to, of the same part or of another one
        public int[] TargetIds { get { return _targetIds; } set { _targetIds = value; } }
        public Selection TargetData { get { return _targetData; } set { _targetData = value; } }
        public double SizeX { get { return _sizeX; } set { _sizeX = value; } }
        public double SizeY { get { return _sizeY; } set { _sizeY = value; } }
        public double Height { get { return _height; } set { _height = value; } }
        //
        public bool UsesEdges
        {
            get { return _operation == CadEditOperationEnum.Fillet || _operation == CadEditOperationEnum.Chamfer; }
        }
        public bool IsBox
        {
            get { return _operation == CadEditOperationEnum.AddBox || _operation == CadEditOperationEnum.CutBox; }
        }
        public bool IsPrimitive
        {
            get
            {
                return IsBox || _operation == CadEditOperationEnum.AddCylinder ||
                       _operation == CadEditOperationEnum.CutCylinder;
            }
        }
        // Works on the part named and not on picked faces or edges
        public bool UsesPart { get { return IsPrimitive || _operation == CadEditOperationEnum.Midsurface; } }
        public bool IsCut
        {
            get { return _operation == CadEditOperationEnum.CutBox || _operation == CadEditOperationEnum.CutCylinder; }
        }


        // Constructors
        public CadEdit()
        {
            _operation = CadEditOperationEnum.Pull;
            _origin = new double[3];
            _axis = new double[] { 0, 0, 1 };
            _xDirection = new double[] { 1, 0, 0 };
            _vector = new double[3];
        }


        // Methods
        /// <summary>
        /// Returns the reason the edit cannot be applied, or null when it is properly defined.
        /// </summary>
        public string CheckValidity()
        {
            if (IsPrimitive)
            {
                if (_partName == null) return "Select a face of the part to place the body on.";
                if (_axis[0] == 0 && _axis[1] == 0 && _axis[2] == 0) return "The direction must not be zero.";
                if (IsBox && Math.Abs(_axis[0] * _xDirection[0] + _axis[1] * _xDirection[1] + _axis[2] * _xDirection[2]) > 1E-6)
                    return "The first side of the box must be perpendicular to its axis.";
                if (_height <= 0) return "The height must be larger than 0.";
                if (IsBox && (_sizeX <= 0 || _sizeY <= 0)) return "The sizes must be larger than 0.";
                if (!IsBox && _value <= 0) return "The radius must be larger than 0.";
                return null;
            }
            if (_operation == CadEditOperationEnum.Midsurface) return _partName == null ? "Select a part." : null;
            //
            if (_creationIds == null || _creationIds.Length == 0)
                return UsesEdges ? "Select at least one edge." : "Select at least one face.";
            if (_operation == CadEditOperationEnum.Pull && _value == 0)
                return "Enter a distance or drag the arrow in the 3D view.";
            if (_operation == CadEditOperationEnum.PullTo && (_targetIds == null || _targetIds.Length != 1))
                return "Select one face to pull up to.";
            if (_operation == CadEditOperationEnum.Move && _vector[0] == 0 && _vector[1] == 0 && _vector[2] == 0)
                return "Enter a distance or drag the hole or the body in the 3D view.";
            if ((UsesEdges || _operation == CadEditOperationEnum.Round) && _value <= 0) return "The value must be larger than 0.";
            return null;
        }
    }
}
