// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using CaeGlobals;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PrePoMax.Rpc
{
    // Clicks a button of the window or of an open dialog, for what only the interface can do: starting the CAD mode, or finishing
    // a dialog. Without a name it lists the buttons that can be seen. A message box is not among them: a question PrePoMax asks is
    // the user's to answer. The click is made after the answer is sent, because a button may open a dialog that waits for the user.
    public static class RpcClickMethod
    {
        // Variables
        // The arguments the method takes; any other is refused before anything is done
        public static readonly string[] Parameters = { "name", "window" };


        // Static methods
        public static string Execute(RpcRequest request, RpcServer server)
        {
            string name = request.GetString("name", null);
            string window = request.GetString("window", null);
            var buttons = server.Form.GetAutomationButtons();
            if (window != null)
            {
                buttons = buttons.Where(button => IsSame(button.Window, window)).ToList();
                if (buttons.Count == 0)
                    throw new RpcException(RpcErrorCode.InvalidParams, "There is no open window '" + window + "' with buttons. " +
                                           "Leave name and window out to list them. Nothing was done.");
            }
            JsonWriter writer = new JsonWriter();
            writer.BeginObject();
            if (name == null)
            {
                writer.BeginArray("buttons");
                foreach (var button in buttons)
                {
                    writer.BeginObject();
                    writer.WriteValue("window", button.Window);
                    writer.WriteValue("name", button.Name);
                    writer.WriteValue("isEnabled", button.IsEnabled);
                    writer.EndObject();
                }
                writer.EndArray();
                writer.EndObject();
                return writer.ToString();
            }
            // A click can change the model on a later turn, when a block of the history would be gone again
            if (server.IsReadOnly)
                throw new RpcException(RpcErrorCode.ApiError, "The automation server is in read only mode, so an automation " +
                                                              "call may not click a button. Nothing was done.");
            var found = buttons.Where(button => IsSame(button.Name, name)).ToList();
            if (found.Count == 0)
                throw new RpcException(RpcErrorCode.InvalidParams, "There is no button '" + name + "' to be seen. Leave name out " +
                                                                   "to list the buttons. Nothing was done.");
            if (found.Count > 1)
                throw new RpcException(RpcErrorCode.InvalidParams, found.Count + " buttons are named '" + name + "', in " +
                                       string.Join(", ", found.Select(button => "'" + button.Window + "'").Distinct()) +
                                       ". Nothing was done; name the window as well.");
            if (!found[0].IsEnabled)
                throw new RpcException(RpcErrorCode.Busy, "The button '" + name + "' is disabled now. Nothing was done.");
            //
            server.Form.ClickForAutomation(found[0].Click);
            writer.WriteValue("clicked", found[0].Name);
            writer.WriteValue("window", found[0].Window);
            writer.EndObject();
            return writer.ToString();
        }
        private static bool IsSame(string first, string second)
        {
            return string.Equals(first.Trim(), second.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
