// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using CaeGlobals;
using PrePoMax.Commands;
using System.Collections.Generic;
using System.Linq;

namespace PrePoMax.Rpc
{
    // Takes the last changes back, or makes them again, as Edit - Undo and Edit - Redo do. Outside the CAD mode one step is one
    // command and an undo replays the history up to the command before it, so on a model that is meshed it can take a while and
    // is answered as a long call. In the CAD mode one step is one line of its list of changes, and is taken back at once.
    //
    // An undo that would run an analysis of the history again is refused unless it is asked for, because the user is asked too.
    public static class RpcUndoMethod
    {
        // Variables
        // The arguments the method takes; any other is refused before anything is done
        public static readonly string[] Parameters = { "steps", "rerun_analyses", "timeout" };
        public static readonly string[] RedoParameters = { "steps", "timeout" };


        // Static methods
        public static string Execute(RpcRequest request, RpcServer server)
        {
            return Execute(request, server, false);
        }
        public static string ExecuteRedo(RpcRequest request, RpcServer server)
        {
            return Execute(request, server, true);
        }
        private static string Execute(RpcRequest request, RpcServer server, bool isRedo)
        {
            Controller controller = server.Controller;
            if (controller == null) throw new RpcException(RpcErrorCode.InternalError, "There is no open model.");
            // The model is put back without a command that could be blocked, so read only is asked here
            if (server.IsReadOnly)
                throw new RpcException(RpcErrorCode.ApiError, "The automation server is in read only mode, so an automation " +
                                                              "call may not change the model. Nothing was done.");
            int steps = request.GetInt("steps", 1);
            if (steps < 1) throw new RpcException(RpcErrorCode.InvalidParams, "The argument steps must be 1 or more. Nothing was done.");
            string name = isRedo ? "redone" : "undone";
            string[] descriptions;
            string[] errors = null;
            if (server.Form.IsCadModeActive)
            {
                descriptions = GetCadModeSteps(controller, isRedo, steps);
                if (descriptions.Length < steps)
                    throw new RpcException(RpcErrorCode.InvalidParams, "Only " + descriptions.Length + " changes made in the CAD " +
                                           "mode can be " + name + " while it is on. Nothing was done.");
                server.Form.InvokeIfRequired(() =>
                {
                    if (isRedo) controller.RedoCadEdit(steps);
                    else controller.UndoCadEdit(steps);
                });
            }
            else
            {
                List<Command> all = controller.GetCommands() ?? new List<Command>();
                int active = controller.GetActiveCommandCount();
                Command[] changed = isRedo ? all.Skip(active).Take(steps).ToArray() :
                                             all.Take(active).Reverse().Take(steps).ToArray();
                if (changed.Length < steps)
                    throw new RpcException(RpcErrorCode.InvalidParams, "Only " + changed.Length + " commands can be " + name +
                                                                       ". Nothing was done.");
                if (!isRedo && !request.GetBool("rerun_analyses", false) &&
                    all.Take(active - steps).Any(command => command is AnalysisCommand))
                    throw new RpcException(RpcErrorCode.InvalidParams, "The history before these commands runs an analysis, which " +
                                           "an undo would run again. Nothing was done. Set rerun_analyses to true if that is " +
                                           "wanted, or change the model back with a call.");
                descriptions = changed.Select(RpcExecMethod.GetDescription).ToArray();
                if (isRedo) server.Form.RedoForAutomation(steps);
                else
                {
                    server.Form.UndoForAutomation(steps);
                    errors = controller.GetCommandCollectionErrors()?.ToArray();
                }
            }
            //
            JsonWriter writer = new JsonWriter();
            writer.BeginObject();
            writer.BeginArray(name);
            foreach (string description in descriptions) writer.WriteValue(description);
            writer.EndArray();
            if (errors != null && errors.Length > 0)
            {
                writer.BeginArray("errors");
                foreach (string error in errors) writer.WriteValue(error);
                writer.EndArray();
            }
            writer.WriteValue("commandCount", controller.GetActiveCommandCount());
            writer.EndObject();
            return writer.ToString();
        }
        private static string[] GetCadModeSteps(Controller controller, bool isRedo, int steps)
        {
            int done;
            string[] labels = controller.GetCadEditSteps(out done);
            if (isRedo) return labels.Skip(done).Take(steps).ToArray();
            return controller.CanUndoCadEdit ? labels.Take(done).Reverse().Take(steps).ToArray() : new string[0];
        }
    }
}
