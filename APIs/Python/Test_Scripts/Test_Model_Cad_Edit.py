#PrePoMax Python Script
#The PrePoMax object is available as 'pmx'
#
#Checks the direct modelling of the CAD mode: pull, fill, fillet, chamfer, move, box and cylinder. Every step
#works on the result of the one before, so it also checks that the edited part can be picked again, and the last
#part is meshed.
#
#L_bracket_r.step is a 100 x 100 x 10 L-bracket with arms 20 wide and a fillet of radius 10 in the inner corner.
#
#  PrePoMax.com -f L_bracket_r.step -u MM_TON_S_C --script Test_Model_Cad_Edit.py -g No -x Yes -w <dir>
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
check(start == 9, "the bracket has 9 faces: " + str(start))

# Pull the end of the lower arm from x = 100 to x = 120: the side face of the arm grows with it
parts.pull_faces(pick('surfaces', [face_at(0, 100)]), 20)
close(face_at(0, 120)["area"], 200, "the pulled end keeps its area")
close(face_at(1, 0)["area"], 1200, "the face beside the pulled end follows it")
check(len(faces()) == 9, "a pull along the arm adds no faces: " + str(len(faces())))

# And back in by the same distance
parts.pull_faces(pick('surfaces', [face_at(0, 120)]), -20)
close(face_at(1, 0)["area"], 1000, "the arm is as long as it was")

# A flat face that a fillet continues takes the fillet along and leaves the other arm where it is
arm = [f for f in faces() if f["type"] == "Plane" and abs(f["c"][0] - 20) < 1e-6][0]
parts.pull_faces(pick('surfaces', [arm]), 2)
check(len(faces()) == 9, "the fillet follows without a step: " + str(len(faces())))
close(face_at(0, 22)["area"], 700, "the arm face moved")
close(face_at(1, 20)["area"], 680, "the other arm is shorter by the way of the fillet")
parts.pull_faces(pick('surfaces', [face_at(0, 22)]), -2)

# The fillet gets another radius and its own again
parts.change_fillets(pick('surfaces', cylinders()), 6)
close(sum(f["area"] for f in cylinders()), 5 * math.pi * 6, "the smaller fillet", 2e-2)
parts.change_fillets(pick('surfaces', cylinders()), 10)
check(len(faces()) == 9, "the bracket has 9 faces again: " + str(len(faces())))

# A hole through the arm, made smaller by pulling a half of its wall
parts.edit_with_cylinder(NAME, 'cut', [80, 10, 10], [0, 0, -1], 4, 10)
hole = [f for f in cylinders() if abs(f["c"][0] - 80) < 5]
close(sum(f["area"] for f in hole), 2 * math.pi * 4 * 10, "the wall of the hole", 2e-2)
parts.pull_faces(pick('surfaces', hole[:1]), 1)
hole = [f for f in cylinders() if abs(f["c"][0] - 80) < 5]
close(sum(f["area"] for f in hole), 2 * math.pi * 3 * 10, "both halves of the hole moved", 2e-2)

# Moved along the arm, picked by a half of it
parts.move_feature(pick('surfaces', hole[:1]), [-20, 2, 0])
hole = [f for f in cylinders() if abs(f["c"][0] - 60) < 5 and abs(f["c"][1] - 12) < 5]
close(sum(f["area"] for f in hole), 2 * math.pi * 3 * 10, "the hole is the same at its new place", 2e-2)

# Filled by picking a half of it
parts.fill_faces(pick('surfaces', hole[:1]))
check(len(faces()) == 9, "the hole is filled: " + str(len(faces())))

# The fillet of the inner corner filled to a sharp corner, then rounded again
parts.fill_faces(pick('surfaces', cylinders()))
check(len(faces()) == 8 and len(cylinders()) == 0, "the fillet is removed: " + str(len(faces())))
corner = [e for e in edges() if abs(e["c"][0] - 20) < 1e-6 and abs(e["c"][1] - 20) < 1e-6]
check(len(corner) == 1, "the sharp corner has one edge: " + str(len(corner)))
parts.fillet_edges(pick('edges', corner), 15)
close(sum(f["area"] for f in cylinders()), 5 * math.pi * 15, "the new fillet", 2e-2)

outer = [e for e in edges() if abs(e["c"][0]) < 1e-6 and abs(e["c"][1]) < 1e-6]
parts.chamfer_edges(pick('edges', outer), 3)
check(len(faces()) == 10, "the chamfer adds a face: " + str(len(faces())))

# A boss on the top
parts.edit_with_box(NAME, 'add', [10, 80, 10], [0, 0, 1], 8, 12, 6)
close(face_at(2, 16)["area"], 96, "the top of the boss")

# The boss moves as well, and a box flush with two edges leaves no step
parts.move_feature(pick('surfaces', [face_at(2, 16)]), [0, -5, 0])
close(face_at(2, 16)["c"][1], 75, "the boss moved")
parts.edit_with_box(NAME, 'add', [95, 10, 10], [0, 0, 1], 10, 20, 4)
close(face_at(0, 100)["area"], 200 + 80, "the flush box continues the end of the arm")

# What cannot work is refused with its reason
refused(lambda: parts.fillet_edges(pick('edges', edges()[:1]), 500), "does not fit")
refused(lambda: parts.pull_faces(pick('surfaces', cylinders()), 1), "cannot be pulled on its own")
refused(lambda: parts.move_feature(pick('surfaces', [face_at(0, 0)]), [0, 1, 0]), "stands free")
refused(lambda: parts.move_feature(pick('surfaces', [face_at(2, 16)]), [0, 0, 1]), "along the face")
refused(lambda: parts.edit_with_cylinder(NAME, 'cut', [900, 0, 0], [0, 0, 1], 1, 1), "does not change")
refused(lambda: parts.pull_faces(pick('surfaces', [face_at(2, 16)]), 0), "distance")

# The edited part is a part as any other
check(pmx.model.mesh.generate(NAME)[NAME] == "", "the edited part must be meshed")
print("TEST PASSED with", len(faces()), "faces and", pmx.model.parts[NAME].element_count
      if hasattr(pmx.model.parts[NAME], 'element_count') else '?', "elements")
