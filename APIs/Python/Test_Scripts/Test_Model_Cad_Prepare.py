#PrePoMax Python Script
#The PrePoMax object is available as 'pmx'
#
#Checks the tools of the CAD mode that prepare a solid for a simulation: pull up to a slanted face and to a face of
#another part, the removal of many small holes and fillets at once, and the midsurface, which is meshed.
#
#L_bracket_r.step is a 100 x 100 x 10 L-bracket with arms 20 wide and a fillet of radius 10 in the inner corner.
#
#  PrePoMax.com -f L_bracket_r.step -u MM_TON_S_C --script Test_Model_Cad_Prepare.py -g No -x Yes -w <dir>
#
#Expected process exit code 0.

import math

parts = pmx.model.geometry.parts
NAME = parts.get_names()[0]


def check(condition, message):
    if not condition:
        raise Exception("TEST FAILED: " + message)


def close(a, b, message, tolerance=1.0E-3):
    check(abs(a - b) <= tolerance * max(1.0, abs(b)), message + ": " + str(a) + " against " + str(b))


def rows(data):
    return [{"id": int(i), "type": str(t), "c": [float(x) for x in c]}
            for i, t, c in zip(list(data.ids), list(data.types), list(data.centroids))]


def faces():
    data = parts[NAME].get_face_data()
    result = rows(data)
    for row, area in zip(result, list(data.areas)):
        row["area"] = float(area)
    return result


def edges():
    return rows(parts[NAME].get_edge_data())


def pick(source, row_list):
    return pmx.create.selection_by_ids('geometry', 'geometry', source, {parts[NAME].id: [r["id"] for r in row_list]})


def face_at(axis, value):
    found = [f for f in faces() if abs(f["c"][axis] - value) < 1e-6 and f["type"] == "Plane"]
    check(len(found) == 1, "one flat face at " + str(axis) + "=" + str(value) + ": " + str(len(found)))
    return found[0]


def cylinders(radius=None):
    return [f for f in faces() if f["type"] == "Cylinder"]


def refused(action, text):
    before = [(f["id"], f["area"]) for f in faces()]
    try:
        action()
    except Exception as error:
        check(text in str(error), "the reason '" + text + "' is missing: " + str(error))
        check([(f["id"], f["area"]) for f in faces()] == before, "a refused edit must not change the part")
        return
    check(False, "an edit that cannot work must be refused: " + text)


start = len(faces())

# Two holes, a blind one with a wider mouth, and a rounded outer corner, removed with one call
parts.edit_with_cylinder(NAME, 'cut', [80, 10, 10], [0, 0, -1], 2, 10)
parts.edit_with_cylinder(NAME, 'cut', [60, 10, 10], [0, 0, -1], 1.5, 8)
parts.edit_with_cylinder(NAME, 'cut', [60, 10, 10], [0, 0, -1], 3, 2)
corner = [e for e in edges() if abs(e["c"][0]) < 1e-6 and abs(e["c"][1]) < 1e-6]
parts.fillet_edges(pick('edges', corner), 2)
small = [f for f in faces() if (f["type"] == "Cylinder" and not (20 < f["c"][0] < 30 and 20 < f["c"][1] < 30))
         or (f["type"] == "Plane" and abs(f["c"][0] - 60) < 1 and 1 < f["c"][2] < 9)]
check(len(small) >= 6, "the small faces are found: " + str(len(small)))
parts.clean_faces(pick('surfaces', small))
check(len(faces()) == start, "all of them are gone: " + str(len(faces())) + " against " + str(start))
close(sum(f["area"] for f in faces() if abs(f["c"][2]) < 1e-6), 3600 + 100 - 25 * math.pi, "the whole bottom is back")

# One that cannot be removed does not stop the others
parts.edit_with_cylinder(NAME, 'cut', [80, 10, 10], [0, 0, -1], 2, 10)
hole = [f for f in faces() if f["type"] == "Cylinder" and abs(f["c"][0] - 80) < 3]
parts.clean_faces(pick('surfaces', hole + [face_at(1, 100)]))
check(len(faces()) == start, "the hole is removed and the end of the arm stays: " + str(len(faces())))

# A box on the arm grows until it meets a slanted face, so its end is slanted as well
inner = [e for e in edges() if abs(e["c"][0] - 20) < 1e-6 and abs(e["c"][1] - 100) < 1e-6][0]
parts.chamfer_edges(pick('edges', [inner]), 15)
slanted = [f for f in faces() if f["type"] == "Plane" and 10 < f["c"][0] < 15 and 90 < f["c"][1] < 95]
check(len(slanted) == 1, "the slanted face: " + str(len(slanted)))
parts.edit_with_box(NAME, 'add', [95, 20, 5], [0, 1, 0], 10, 10, 5)
target = [f for f in faces() if f["type"] == "Plane" and 10 < f["c"][0] < 15 and 90 < f["c"][1] < 95]
# The plane of the chamfer, y = 105 - x, falls below the box, which is refused; the parallel top of the arm is not
refused(lambda: parts.pull_faces_to(pick('surfaces', [face_at(1, 25)]), pick('surfaces', target)), "cover")
parts.pull_faces_to(pick('surfaces', [face_at(1, 25)]), pick('surfaces', [face_at(1, 100)]))
close(sum(f["area"] for f in faces() if f["type"] == "Plane" and abs(f["c"][1] - 100) < 1e-6), 100 + 50, "the box is as high as the arm")
refused(lambda: parts.pull_faces_to(pick('surfaces', cylinders()), pick('surfaces', [face_at(1, 100)])), "flat face")

# The bracket is a plate 10 thick
name = parts.create_midsurface(NAME)
check(name.startswith(NAME) and name in list(parts.get_names()), "the midsurface is a part named after the solid: " + str(name))
middle = parts[name].get_face_data()
check(all(abs(float(c[2]) - 5) < 1e-6 for c in middle.centroids), "it lies in the middle")
check(len(faces()) > start, "the solid stays")
check(pmx.model.mesh.generate(name)[name] == "", "the midsurface must be meshed")

# A target of another part
parts.translate([name], [0, 0, 45])
data = parts[name].get_face_data()
target = pmx.create.selection_by_ids('geometry', 'geometry', 'surfaces', {parts[name].id: [int(data.ids[0])]})
parts.pull_faces_to(pick('surfaces', [face_at(2, 10)]), target)
check(abs(max(f["c"][2] for f in faces()) - 50) < 1e-6, "the solid reaches the other part")
print("TEST PASSED")
