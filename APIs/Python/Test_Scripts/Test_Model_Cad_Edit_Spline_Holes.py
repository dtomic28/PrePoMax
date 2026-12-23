#PrePoMax Python Script
#The PrePoMax object is available as 'pmx'
#
#Checks that the direct modelling takes a cylinder a CAD system exported as a spline surface for a cylinder: the
#picked half of a hole takes the other half along.
#
#spline_holes.brep is a plate 20 thick with six through holes of radius 5, each of two spline halves.
#
#  PrePoMax.com -f spline_holes.brep -u MM_TON_S_C --script Test_Model_Cad_Edit_Spline_Holes.py -g No -x Yes -w <dir>
#
#Expected process exit code 0.

import math

parts = pmx.model.geometry.parts
NAME = parts.get_names()[0]


def check(condition, message):
    if not condition:
        raise Exception("TEST FAILED: " + message)


def walls():
    data = parts[NAME].get_face_data()
    return [(int(i), float(a)) for i, a, t in zip(list(data.ids), list(data.areas), list(data.types)) if str(t) != "Plane"]


def pick(face_id):
    return pmx.create.selection_by_ids('geometry', 'geometry', 'surfaces', {parts[NAME].id: [face_id]})


check(len(walls()) == 12, "six holes of two halves: " + str(len(walls())))
area = math.pi * 5 * 20

# A hole of radius 5 pulled by -1 has the radius 6 on both halves
parts.pull_faces(pick(walls()[0][0]), -1)
larger = [a for _, a in walls() if a > 1.1 * area]
check(len(larger) == 2, "both halves of one hole are larger: " + str(len(larger)))
check(abs(sum(larger) - 2 * math.pi * 6 * 20) < 0.02 * sum(larger), "the wall of the larger hole: " + str(sum(larger)))

# Every hole is filled by one of its halves
for count in range(5, -1, -1):
    parts.fill_faces(pick(walls()[0][0]))
    check(len(walls()) == 2 * count, "a hole is filled: " + str(len(walls())))
print("TEST PASSED")
