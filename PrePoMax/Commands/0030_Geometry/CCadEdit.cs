// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using CaeGlobals;
using CaeMesh;
using PrePoMax.Python.Journal;

namespace PrePoMax.Commands
{
    [PmxType(10561)]
    class CCadEdit : PreprocessCommand
    {
        // Variables
        [PmxKey(0)] private CadEdit _cadEdit;


        // Constructor
        public CCadEdit(CadEdit cadEdit)
            : base("CAD edit")
        {
            _cadEdit = cadEdit.DeepClone();
        }


        // Methods
        public override bool Execute(Controller receiver)
        {
            receiver.ApplyCadEdit(_cadEdit.DeepClone());
            return true;
        }
        public override void ToPython(PythonJournalWriter writer)
        {
            const string parts = "pmx.model.geometry.parts";
            string call;
            if (_cadEdit.IsPrimitive)
            {
                string partName = PythonValueFormatter.Text(_cadEdit.PartName);
                string mode = PythonValueFormatter.Text(_cadEdit.IsCut ? "cut" : "add");
                string origin = PythonValueFormatter.List(_cadEdit.Origin);
                string axis = PythonValueFormatter.List(_cadEdit.Axis);
                string height = PythonValueFormatter.Number(_cadEdit.Height);
                if (_cadEdit.IsBox)
                    call = writer.Call(parts, "edit_with_box", partName, mode, origin, axis,
                                       PythonValueFormatter.Number(_cadEdit.SizeX),
                                       PythonValueFormatter.Number(_cadEdit.SizeY), height,
                                       PythonValueFormatter.List(_cadEdit.XDirection));
                else
                    call = writer.Call(parts, "edit_with_cylinder", partName, mode, origin, axis,
                                       PythonValueFormatter.Number(_cadEdit.Value), height);
            }
            else if (_cadEdit.Operation == CadEditOperationEnum.Midsurface)
                call = writer.Call(parts, "create_midsurface", PythonValueFormatter.Text(_cadEdit.PartName));
            else
            {
                string selection = PythonSelectionEmitter.Emit(writer, _cadEdit.CreationData);
                string value = PythonValueFormatter.Number(_cadEdit.Value);
                if (_cadEdit.Operation == CadEditOperationEnum.Pull)
                    call = writer.Call(parts, "pull_faces", selection, value);
                else if (_cadEdit.Operation == CadEditOperationEnum.PullTo)
                    call = writer.Call(parts, "pull_faces_to", selection,
                                       PythonSelectionEmitter.Emit(writer, _cadEdit.TargetData));
                else if (_cadEdit.Operation == CadEditOperationEnum.Clean)
                    call = writer.Call(parts, "clean_faces", selection);
                else if (_cadEdit.Operation == CadEditOperationEnum.Fill)
                    call = writer.Call(parts, "fill_faces", selection);
                else if (_cadEdit.Operation == CadEditOperationEnum.Round)
                    call = writer.Call(parts, "change_fillets", selection, value);
                else if (_cadEdit.Operation == CadEditOperationEnum.Move)
                    call = writer.Call(parts, "move_feature", selection, PythonValueFormatter.List(_cadEdit.Vector));
                else if (_cadEdit.Operation == CadEditOperationEnum.Fillet)
                    call = writer.Call(parts, "fillet_edges", selection, value);
                else call = writer.Call(parts, "chamfer_edges", selection, value);
            }
            writer.Statement(call);
            writer.CountEmittedCommand();
        }
        public override string GetCommandString()
        {
            return base.GetCommandString() + ": " + _cadEdit.Operation;
        }
    }
}
