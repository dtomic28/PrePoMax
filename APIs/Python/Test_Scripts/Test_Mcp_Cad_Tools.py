#PrePoMax Python Script
#The PrePoMax object is available as 'pmx'
#
#Checks the tools of the automation server for work on the geometry together with the user: undo and redo, the
#selection, the buttons of the window and the picture of it, and the calls behind them: an edit tried with
#preview=True, the search for small holes and fillets and the alignment of two parts. They are driven over the MCP
#endpoint of a windowless session opened on L_bracket_r.step.
#
#  PrePoMax.com --script Test_Mcp_Cad_Tools.py -g No -x Yes -w <dir>
#
#Expected process exit code 0.

import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import urllib.request

# A console program started from a process without a visible console opens a window of its own
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)

MODELS = os.path.join(os.path.dirname(os.path.abspath(sys.argv[0])), "Models")
MODEL = "L_bracket_r.step"
SESSIONS = os.path.join(os.environ["LOCALAPPDATA"], "PrePoMax", "sessions")
PROTOCOL_VERSION = "2024-11-05"
CHILD_TIMEOUT = 600
SET_UP = """
import json
parts = pmx.model.geometry.parts
name = parts.get_names()[0]
def faces(part=None):
    data = parts[part or name].get_face_data()
    return [(int(i), str(t), float(a), [float(x) for x in c]) for i, t, a, c in
            zip(list(data.ids), list(data.types), list(data.areas), list(data.centroids))]
def pick(ids, part=None, source='surfaces'):
    return pmx.create.selection_by_ids('geometry', 'geometry', source, {parts[part or name].id: ids})
def at(axis, value, part=None):
    return [f[0] for f in faces(part) if f[1] == 'Plane' and abs(f[3][axis] - value) < 1e-6]
"""


def check(condition, message):
    if not condition:
        raise Exception("TEST FAILED: " + message)


def free_port(first=8840):
    for port in range(first, first + 40):
        probe = socket.socket()
        try:
            probe.bind(("127.0.0.1", port))
            return port
        except OSError:
            continue
        finally:
            probe.close()
    raise Exception("TEST FAILED: no free port to test with")


class Endpoint(object):
    """The MCP endpoint of the recording session."""

    def __init__(self, url, token):
        self.url = url
        self.token = token
        self._id = 0
        self.call("initialize", {"protocolVersion": PROTOCOL_VERSION, "capabilities": {},
                                 "clientInfo": {"name": "Test_Journal_Region_Names", "version": "1.0"}})
        self.notify("notifications/initialized")

    def _post(self, message, timeout):
        request = urllib.request.Request(self.url, data=json.dumps(message).encode("utf-8"), method="POST")
        request.add_header("Content-Type", "application/json")
        request.add_header("Authorization", "Bearer " + self.token)
        with urllib.request.urlopen(request, timeout=timeout) as answer:
            return answer.status, answer.read().decode("utf-8")

    def call(self, method, parameters=None, timeout=300):
        self._id += 1
        message = {"jsonrpc": "2.0", "id": self._id, "method": method}
        if parameters is not None:
            message["params"] = parameters
        status, text = self._post(message, timeout)
        check(status == 200, method + " answered HTTP " + str(status) + ": " + text)
        answer = json.loads(text)
        check("error" not in answer, method + " failed: " + str(answer.get("error")))
        return answer["result"]

    def notify(self, method):
        status, text = self._post({"jsonrpc": "2.0", "method": method}, 60)
        check(status == 202, method + " answered HTTP " + str(status) + ": " + text)

    def json_tool(self, name, arguments=None):
        result = self.call("tools/call", {"name": name, "arguments": arguments or {}})
        text = result["content"][0]["text"]
        check(not result.get("isError"), name + " reported an error: " + text)
        return json.loads(text)


class ChildSession(object):
    """A PrePoMax session with no window of its own, opened on the model."""

    def __init__(self):
        self.directory = tempfile.mkdtemp(prefix="journal_region_names_")
        self.log = open(os.path.join(self.directory, "child.log"), "w")
        arguments = [sys.executable, "--rpc", "On", "--rpcPort", str(free_port()), "-g", "No",
                     "--noSettingsSave", "--timeout", str(CHILD_TIMEOUT), "-w", self.directory,
                     "-f", os.path.join(MODELS, MODEL), "-u", "MM_TON_S_C"]
        self.process = subprocess.Popen(arguments, stdout=self.log, stderr=subprocess.STDOUT, creationflags=NO_WINDOW)

    def endpoint(self, timeout=120.0):
        path = os.path.join(SESSIONS, str(self.process.pid) + ".json")
        deadline = time.time() + timeout
        while time.time() < deadline:
            check(self.process.poll() is None, "the recording session exited early")
            if os.path.exists(path):
                try:
                    info = json.load(open(path))
                    if info.get("url"):
                        return Endpoint(info["url"], info["token"])
                except (ValueError, IOError):
                    pass
            time.sleep(0.2)
        raise Exception("TEST FAILED: no session file appeared at " + path)

    def close(self):
        if self.process.poll() is None:
            self.process.kill()
            self.process.wait()
        self.log.close()
        shutil.rmtree(self.directory, ignore_errors=True)


def wait_until_idle(endpoint, timeout=120.0):
    deadline = time.time() + timeout
    while time.time() < deadline:
        if endpoint.json_tool("get_status")["isIdle"]:
            return
        time.sleep(0.2)
    raise Exception("TEST FAILED: the recording session stayed busy")


def run(endpoint, source):
    """Runs the source and returns what it printed last, read as JSON."""
    # An undo rebuilds the model from its beginning, which empties the scope of the calls before it
    result = endpoint.json_tool("run_python", {"source": SET_UP + source})
    check(not result.get("failed"), "the call failed: " + str(result.get("error")))
    return json.loads(result["output"].strip().splitlines()[-1]), result


def refusal(endpoint, name, arguments, text):
    result = endpoint.call("tools/call", {"name": name, "arguments": arguments})
    answer = result["content"][0]["text"]
    check(result.get("isError") and text in answer, name + " must be refused with '" + text + "': " + answer)


def check_preview(endpoint):
    end = "pick(at(0, 100))"
    before = endpoint.json_tool("get_status")["model"]["commandCount"]
    answer, _ = run(endpoint, "print(json.dumps(parts.pull_faces(%s, 20, preview=True)))" % end)
    check(answer["possible"] and abs(answer["volume_after"] - answer["volume_before"] - 4000) < 1, "the pull: " + str(answer))
    answer, _ = run(endpoint, "print(json.dumps(parts.change_fillets(pick([f[0] for f in faces() if f[1] == 'Cylinder']), "
                              "500, preview=True)))")
    check(not answer["possible"] and "does not fit" in answer["error"], "a fillet that does not fit: " + str(answer))
    answer, _ = run(endpoint, "print(json.dumps([len(faces()), at(0, 100)]))")
    check(answer[0] == 9 and len(answer[1]) == 1, "a preview must not change the part: " + str(answer))
    after = endpoint.json_tool("get_status")["model"]["commandCount"]
    check(before == after, "a preview must not be recorded: " + str(before) + ", " + str(after))


def check_undo(endpoint):
    _, result = run(endpoint, "parts.pull_faces(pick(at(0, 100)), 20)\n"
                              "parts.edit_with_cylinder(name, 'cut', [80, 10, 10], [0, 0, -1], 2, 10)\nprint(1)")
    check(len(result["recordedCommands"]) == 2, "two commands: " + str(result["recordedCommands"]))
    count = endpoint.json_tool("get_status")["model"]["commandCount"]
    #
    answer = endpoint.json_tool("undo", {"steps": 1})
    check(len(answer["undone"]) == 1 and "CutCylinder" in answer["undone"][0] and answer["commandCount"] == count - 1,
          "the last command must be undone: " + str(answer))
    state, _ = run(endpoint, "print(json.dumps([len(faces()), len(at(0, 120))]))")
    check(state == [9, 1], "the hole is gone and the pull stays: " + str(state))
    answer = endpoint.json_tool("undo")
    state, _ = run(endpoint, "print(json.dumps([len(faces()), len(at(0, 100))]))")
    check(state == [9, 1], "the part is as it was: " + str(state))
    answer = endpoint.json_tool("redo", {"steps": 2})
    check(len(answer["redone"]) == 2 and answer["commandCount"] == count, "both are made again: " + str(answer))
    state, _ = run(endpoint, "print(json.dumps([len(faces()) > 9, len(at(0, 120))]))")
    check(state == [True, 1], "the hole is back: " + str(state))
    refusal(endpoint, "redo", {}, "Only 0 commands")
    refusal(endpoint, "undo", {"steps": 500}, "Nothing was done")


def check_small_features(endpoint):
    small, _ = run(endpoint, "small = parts.find_small_features(name, max_diameter=5, max_radius=1)\nprint(json.dumps(small))")
    check(len(small) == 1 and small[0]["kind"] == "hole" and abs(small[0]["size"] - 4) < 1e-6, "one hole: " + str(small))
    every, _ = run(endpoint, "print(json.dumps(parts.find_small_features(name)))")
    check(sorted(item["kind"] for item in every) == ["fillet", "hole"], "the fillet is found as well: " + str(every))
    state, _ = run(endpoint, "parts.clean_faces(pick(small[0]['face_ids']))\nprint(json.dumps(len(faces())))")
    check(state == 9, "the hole is removed: " + str(state))


def check_selection(endpoint):
    run(endpoint, "pmx.selection.clear_highlight()\nprint(1)")
    answer = endpoint.json_tool("get_selection")
    check(answer["target"] == "none" and answer["count"] == 0, "nothing is picked: " + str(answer))
    wanted, _ = run(endpoint, "ids = [f[0] for f in faces() if f[1] == 'Cylinder']\n"
                              "pmx.selection.highlight(pick(ids))\nprint(json.dumps(ids))")
    answer = endpoint.json_tool("get_selection")
    check([item["id"] for item in answer["items"]] == wanted, "the ids are those of the pick: " + str(answer))
    item = answer["items"][0]
    check(item["kind"] == "face" and item["isFillet"] and abs(item["radius"] - 10) < 1e-6, "the fillet: " + str(item))
    check(len(item["normal"]) == 3 and answer["partNames"] == [item["partName"]], "its place: " + str(answer))
    run(endpoint, "pmx.selection.highlight(pick([1], source='edges'))\nprint(1)")
    item = endpoint.json_tool("get_selection")["items"][0]
    check(item["kind"] == "edge" and item["id"] == 1 and item["length"] > 0, "an edge: " + str(item))


def check_align(endpoint):
    """A copy is turned and moved away, and lined up with the bracket again."""
    names, _ = run(endpoint, "parts.translate([name], [0, 0, 50], 1)\n"
                             "other = [n for n in parts.get_names() if n != name][0]\nprint(json.dumps([name, other]))")
    state, _ = run(endpoint, "moved = parts.align(pick(at(2, 50, other), other), pick(at(2, 10)), distance=3)\n"
                             "print(json.dumps([moved, at(2, 13, other) != [], len(faces(other))]))")
    check(state == [names[1], True, 9], "the copy stands 3 above the bracket: " + str(state))
    refusal(endpoint, "run_python", {"source": SET_UP + "parts.align(pick(at(2, 10)), pick(at(0, 120)))"}, "different parts")


def check_window(endpoint):
    """The CAD mode has no button in a session without a window; the picture is taken all the same."""
    refusal(endpoint, "click_button", {"name": "CAD mode"}, "Nothing was done")
    buttons = endpoint.json_tool("click_button")["buttons"]
    check(any(button["window"] == "main" for button in buttons), "the buttons are listed: " + str(buttons)[:200])
    picture = endpoint.json_tool("screenshot", {"area": "window"})
    check(picture["length"] > 0, "the picture of the window: " + str(picture))
    os.remove(picture["fileName"])
    refusal(endpoint, "screenshot", {"area": "window", "magnification": 2}, "only for a picture of the viewport")


def main():
    session = ChildSession()
    try:
        endpoint = session.endpoint()
        wait_until_idle(endpoint)
        check_preview(endpoint)
        check_undo(endpoint)
        check_small_features(endpoint)
        check_selection(endpoint)
        check_align(endpoint)
        check_window(endpoint)
    finally:
        session.close()
    print("TEST PASSED")


main()
