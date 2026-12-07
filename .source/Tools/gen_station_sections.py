"""
產生追加的太空站艙段（DMSE_StationSection_G 以後）到 1.7/Defs/Structures/StationSection_Extra.xml。
Generates the extra station sections (DMSE_StationSection_G onward) into 1.7/Defs/Structures/StationSection_Extra.xml.

每個艙段由矩形聯集描述外形：外形邊緣（8 鄰格任一在外）是船殼，凸角整格去掉（與匯出的 A–F 一樣斜切）。
內牆、門與家具以座標列出；露天甲板（deck）不鋪船殼、不加屋頂。腳本會檢查家具重疊、壓到牆或出界，再寫檔。
Each section is a union of rects: its rim (any of the 8 neighbours outside) becomes hull and convex corners are cut
off, like the exported A–F. Inner walls, doors and furniture are listed by coordinate; open decks get neither hull
nor roof. The script checks furniture for overlaps, walls and bounds before it writes.

座標 / Coordinates: x 向右、z 向上，(0,0) 是左下角。偶數尺寸的物件朝北時往 +x/+z 延伸（RimWorld GenAdj 慣例）。
x right, z up, (0,0) bottom-left. Even-sized things facing north extend toward +x/+z (RimWorld's GenAdj rule).

Usage: python .source/Tools/gen_station_sections.py
"""
import os
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
OUT = os.path.join(ROOT, '1.7', 'Defs', 'Structures', 'StationSection_Extra.xml')

FLOOR = 'DMS_LightPlatform'
DECK = 'DMS_OrbitalPlatform'
HULL = 'DMSE_PlatformHull'

# 尺寸（朝北）。Size facing north.
SIZES = {
    'Bed': (1, 2), 'HospitalBed': (1, 2), 'Battery': (1, 2), 'Shelf': (2, 1), 'ToolCabinet': (2, 1),
    'DMS_FacilityDataRack': (2, 1), 'DMS_Personallocker_Large': (3, 1), 'DMS_Building_Machine_Medium': (3, 1),
    'DMS_Building_Eletric_Medium': (3, 1), 'DMS_LogisticContainer': (2, 2), 'AncientSmallContainer': (2, 2),
    'DMS_Benches': (2, 1), 'Table1x2c': (1, 2), 'SolarGenerator': (4, 4),
    'HydroponicsBasin': (1, 4), 'CommsConsole': (3, 2), 'MultiAnalyzer': (2, 2), 'DMS_MachineCabinet': (2, 1),
    'Table2x2c': (2, 2), 'ElectricStove': (3, 1),
}
STUFF = {'Bed': 'Steel', 'HospitalBed': 'Steel', 'Shelf': 'Steel', 'Autodoor': 'Steel', 'Wall': 'Steel',
         HULL: 'Steel', 'EndTable': 'Steel', 'Table1x2c': 'Steel', 'DiningChair': 'Steel', 'Barricade': 'Steel',
         'Dresser': 'Steel', 'Table2x2c': 'Steel'}
TEMPS = {'Heater': 21, 'Cooler': 21}
# 壁掛物與 GenAdj.CardinalDirections（北、東、南、西）。Wall attachments and GenAdj.CardinalDirections (N, E, S, W).
ATTACHMENTS = {'DMS_EmergencyLamp', 'DMS_Building_Camera'}
CARDINAL = [(0, 1), (1, 0), (0, -1), (-1, 0)]


def occupied(x, z, size, rot):
    """GenAdj.OccupiedRect 的格子 / the cells of GenAdj.OccupiedRect."""
    sx, sz = size
    if rot in (1, 3):
        sx, sz = sz, sx
    # 偶數邊：北 +x+z、東 +x-z、南 -x-z、西 -x+z
    # even sides: N +x+z, E +x-z, S -x-z, W -x+z
    px = 1 if rot in (0, 1) else -1
    pz = 1 if rot in (0, 3) else -1
    def span(c, n, sign):
        lo = c - (n - 1) // 2 if sign > 0 else c - n // 2
        return range(lo, lo + n)
    return [(i, j) for i in span(x, sx, px) for j in span(z, sz, pz)]


def rect(x0, z0, x1, z1):
    return {(x, z) for x in range(x0, x1 + 1) for z in range(z0, z1 + 1)}


class Section:
    def __init__(self, name, comment, shape, deck=(), walls=(), doors=(), things=(), conduits=()):
        self.name, self.comment = name, comment
        self.shape = set(shape)
        self.deck = set(deck)
        self.walls = list(walls)
        self.doors = list(doors)       # (x, z)
        self.things = list(things)     # (def, x, z, rot)
        self.conduits = set(conduits)  # 露天甲板下的隱藏導線 / extra hidden conduit, e.g. under an open deck


def rim(shape):
    hull, cut = set(), set()
    for (x, z) in shape:
        out4 = [(x + dx, z + dz) not in shape for dx, dz in ((1, 0), (-1, 0), (0, 1), (0, -1))]
        if (out4[0] or out4[1]) and (out4[2] or out4[3]):
            cut.add((x, z))
            continue
        if any((x + dx, z + dz) not in shape for dx in (-1, 0, 1) for dz in (-1, 0, 1)):
            hull.add((x, z))
    return hull, cut


def runs(cells):
    """把格子合成每列的水平線段 / merge cells into horizontal runs per row."""
    out = []
    for z in sorted({c[1] for c in cells}):
        xs = sorted(c[0] for c in cells if c[1] == z)
        start = prev = xs[0]
        for x in xs[1:] + [None]:
            if x is not None and x == prev + 1:
                prev = x
                continue
            out.append((start, z, prev - start + 1))
            if x is not None:
                start = prev = x
    return out


def build(sec, errors):
    hull, cut = rim(sec.shape - sec.deck)
    body = (sec.shape - sec.deck) - cut
    hull -= set(sec.doors)
    walls = set(sec.walls) - set(sec.doors)
    floor_all = body | sec.deck
    xs = [c[0] for c in floor_all]
    zs = [c[1] for c in floor_all]
    if min(xs) != 0 or min(zs) != 0:
        errors.append(f'{sec.name}: origin is not (0,0)')
    size = (max(xs) + 1, max(zs) + 1)

    for d in sec.doors:
        if d not in floor_all:
            errors.append(f'{sec.name}: door {d} off the floor')
    blocked = hull | walls | set(sec.doors)
    used = {}
    for (d, x, z, rot) in sec.things:
        for c in occupied(x, z, SIZES.get(d, (1, 1)), rot):
            if c not in floor_all:
                errors.append(f'{sec.name}: {d} at {(x, z)} covers {c} off the floor')
            elif c in blocked:
                errors.append(f'{sec.name}: {d} at {(x, z)} covers wall/hull/door {c}')
            elif c in used:
                errors.append(f'{sec.name}: {d} at {(x, z)} overlaps {used[c]} at {c}')
            used[c] = d
    # 壁掛物（isAttachment）要在 pos + CardinalDirections[rot] 有牆，否則 PowerConnectionMaker 會 NRE。
    # Wall attachments need a wall at pos + CardinalDirections[rot], or PowerConnectionMaker throws an NRE.
    wallish = hull | walls
    for (d, x, z, rot) in sec.things:
        if d in ATTACHMENTS:
            dx, dz = CARDINAL[rot]
            if (x + dx, z + dz) not in wallish:
                ok = [r for r, (ax, az) in enumerate(CARDINAL) if (x + ax, z + az) in wallish]
                errors.append(f'{sec.name}: {d} at {(x, z)} rot {rot} has no wall behind it (valid rots: {ok})')

    def door_rot(x, z):
        return 1 if ((x, z - 1) in blocked or (x, z + 1) in blocked) and not (
            (x - 1, z) in blocked or (x + 1, z) in blocked) else 0

    L = []
    L.append(f'  <!-- {sec.comment} -->')
    L.append('  <Fortified.Structures.FFF_StructureDef>')
    L.append(f'    <defName>{sec.name}</defName>')
    L.append(f'    <size>({size[0]}, {size[1]})</size>')
    L.append('    <disableSuggestedRoof>True</disableSuggestedRoof>')
    L.append('    <elements>')

    def rect_el(cls, d, x, z, w, h=1, stuff=None):
        L.append(f'      <li Class="Fortified.Structures.FFF_Element_{cls}">')
        L.append(f'        <def>{d}</def>')
        L.append(f'        <pos>({x}, 0, {z})</pos>')
        L.append(f'        <size>({w}, {h})</size>')
        if stuff:
            L.append(f'        <stuff>{stuff}</stuff>')
        L.append('      </li>')

    def thing_el(d, x, z, rot=0):
        L.append('      <li Class="Fortified.Structures.FFF_Element_Thing">')
        L.append(f'        <def>{d}</def>')
        L.append(f'        <pos>({x}, 0, {z})</pos>')
        if rot:
            L.append(f'        <rot>{rot}</rot>')
        if d in STUFF:
            L.append(f'        <stuff>{STUFF[d]}</stuff>')
        if d in TEMPS:
            L.append(f'        <targetTemperature>{TEMPS[d]}</targetTemperature>')
        L.append('      </li>')

    for (x, z, w) in runs(body):
        rect_el('TerrainRect', FLOOR, x, z, w)
    if sec.deck:
        for (x, z, w) in runs(sec.deck):
            rect_el('TerrainRect', DECK, x, z, w)
    for (x, z, w) in runs(hull):
        rect_el('ThingRect', HULL, x, z, w, stuff='Steel')
    if walls:
        for (x, z, w) in runs(walls):
            rect_el('ThingRect', 'Wall', x, z, w, stuff='Steel')
    # 牆與船殼下的隱藏導線，讓整個艙段同一個電網。Hidden conduit under walls and hull: one power net per section.
    for (x, z, w) in runs(hull | walls | sec.conduits):
        rect_el('ThingRect', 'HiddenConduit', x, z, w)
    for (x, z) in sorted(sec.doors, key=lambda c: (c[1], c[0])):
        thing_el('Autodoor', x, z, door_rot(x, z))
    for (d, x, z, rot) in sec.things:
        thing_el(d, x, z, rot)
    for (x, z, w) in runs(body):
        rect_el('RoofRect', 'RoofConstructed', x, z, w)
    L.append('    </elements>')
    L.append('  </Fortified.Structures.FFF_StructureDef>')
    return '\n'.join(L), size, floor_all, blocked, used


# ---------------------------------------------------------------------------------------------------- sections

SECTIONS = []

# G 醫療艙：西側氣閘前室 + 病房。Infirmary: west airlock antechamber + ward. 19x9, one outer door west.
SECTIONS.append(Section(
    'DMSE_StationSection_G', 'G 醫療艙 Infirmary (19x9): antechamber and ward, outer door west',
    rect(0, 0, 18, 8),
    walls=[(6, z) for z in range(1, 8)],
    doors=[(0, 4), (6, 4)],
    things=[
        ('DMS_Personallocker_Large', 3, 7, 0), ('Heater', 1, 7, 0), ('DMS_EmergencyLamp', 5, 7, 0),
        ('DMS_Waterdispenser', 1, 1, 0), ('OxygenPump', 5, 1, 0), ('DMS_Building_Camera', 1, 5, 3),
        ('HospitalBed', 8, 6, 0), ('HospitalBed', 10, 6, 0), ('HospitalBed', 12, 6, 0), ('HospitalBed', 14, 6, 0),
        ('HospitalBed', 8, 2, 2), ('HospitalBed', 10, 2, 2), ('HospitalBed', 12, 2, 2), ('HospitalBed', 14, 2, 2),
        ('EndTable', 9, 7, 0), ('EndTable', 13, 7, 0), ('EndTable', 9, 1, 0), ('EndTable', 13, 1, 0),
        ('Shelf', 16, 4, 0), ('Shelf', 16, 3, 0), ('Battery', 16, 6, 0), ('Heater', 17, 7, 0),
        ('DMS_CrateSmall_Prosthetic', 17, 6, 2), ('DMS_CrateSmall_Parts', 17, 2, 2), ('ToolCabinet', 16, 1, 0),
        ('OxygenPump', 7, 4, 0), ('DMS_EmergencyLamp', 11, 7, 0), ('DMS_Building_Sensor', 7, 7, 0),
    ]))

# H 十字樞紐：四面各一扇外門。Cross junction: an outer door on each side. 11x11 octagon.
octagon = set()
for z in range(11):
    inset = max(0, 3 - z, z - 7)
    octagon |= {(x, z) for x in range(inset, 11 - inset)}
SECTIONS.append(Section(
    'DMSE_StationSection_H', 'H 十字樞紐 Cross junction (11x11): an outer door on each side',
    octagon,
    doors=[(5, 0), (5, 10), (0, 5), (10, 5)],
    things=[
        ('DMS_Turret_Sentry', 5, 5, 0), ('OxygenPump', 3, 3, 0), ('Battery', 7, 7, 0), ('Heater', 2, 4, 0),
        ('DMS_EmergencyLamp', 1, 6, 3), ('DMS_EmergencyLamp', 9, 4, 1), ('DMS_Building_Camera', 9, 6, 1),
    ]))

# I 貨艙：兩端外門，中央走道兩側貨架與貨櫃。Cargo hold: doors at both ends, shelves and containers off a central aisle. 25x11.
I_things = [('Shelf', x, 9, 0) for x in (3, 6, 9, 15, 18, 21)] + [('Shelf', x, 1, 0) for x in (3, 6, 9, 15, 18, 21)]
I_things += [('DMS_LogisticContainer', x, 7, 0) for x in (3, 7, 15, 19)]
I_things += [('AncientSmallContainer', x, 2, 0) for x in (3, 19)] + [('DMS_LogisticContainer', x, 2, 0) for x in (7, 15)]
I_things += [
    ('DMS_Turret_Sentry', 12, 5, 0), ('DMS_EmergencyLamp', 1, 1, 2), ('DMS_EmergencyLamp', 23, 9, 0),
    ('OxygenPump', 1, 7, 0), ('Heater', 23, 7, 0), ('Battery', 23, 2, 0), ('DMS_Building_Camera', 1, 3, 3),
    ('ToolCabinet', 12, 9, 0), ('DMS_CrateSmall_Material', 12, 1, 0), ('DMS_CrateSmall_Parts', 13, 1, 0),
]
SECTIONS.append(Section(
    'DMSE_StationSection_I', 'I 貨艙 Cargo hold (25x11): outer doors west and east, shelves along a central aisle',
    rect(0, 0, 24, 10),
    doors=[(0, 5), (24, 5)],
    things=I_things))

# J 轉角走廊：西端與北端各一扇外門（L 形）。Elbow corridor: outer doors west and north (L-shaped). 15x15.
SECTIONS.append(Section(
    'DMSE_StationSection_J', 'J 轉角走廊 Elbow corridor (15x15): outer doors west and north',
    rect(0, 0, 14, 6) | rect(8, 0, 14, 14),
    doors=[(0, 3), (11, 14)],
    things=[
        ('DMS_Benches', 3, 1, 0), ('DMS_Benches', 3, 5, 0), ('DMS_EmergencyLamp', 7, 5, 0),
        ('DMS_EmergencyLamp', 13, 9, 1), ('OxygenPump', 13, 1, 0), ('Battery', 13, 4, 0),
        ('DMS_Building_Camera', 9, 12, 3), ('DMS_Turret_Sentry', 12, 3, 0), ('Heater', 9, 1, 0),
        ('DMS_Building_Machine_Medium', 10, 7, 1),
    ]))

# K 起降甲板：7x7 氣閘艙（西側外門）通往 21x21 露天甲板，運輸艙與穿梭機可降落。
# Landing deck: a 7x7 airlock pod (outer door west) leading onto an open 21x21 deck where pods and shuttles can land.
K_deck = rect(7, 0, 27, 20)
K_things = [
    ('DMS_Personallocker_Large', 3, 12, 0), ('OxygenPump', 1, 8, 0), ('DMS_EmergencyLamp', 5, 8, 2),
    ('Battery', 5, 11, 0), ('DMS_Building_Sensor', 1, 12, 0),
    ('StandingLamp', 8, 1, 0), ('StandingLamp', 26, 1, 0), ('StandingLamp', 8, 19, 0),
    ('StandingLamp', 26, 19, 0), ('AncientAntenna', 26, 10, 0), ('Turret_MiniTurret', 9, 3, 0),
    ('Turret_MiniTurret', 9, 17, 0), ('DMS_LogisticContainer', 25, 4, 0), ('DMS_LogisticContainer', 25, 15, 0),
]
K_things += [('Barricade', 27, z, 0) for z in range(6, 15) if z != 10]
# 甲板下 H 形導線，從氣閘艙船殼接到迷你砲塔、天線與甲板燈。
# H-shaped conduit under the deck, from the pod hull to the mini turrets, antenna and deck lamps.
K_conduits = rect(7, 10, 26, 10) | rect(9, 1, 9, 19) | rect(26, 1, 26, 19)
SECTIONS.append(Section(
    'DMSE_StationSection_K', 'K 起降甲板 Landing deck (28x21): airlock pod with an outer door west, open deck east',
    rect(0, 7, 6, 13) | K_deck,
    deck=K_deck,
    doors=[(0, 10), (6, 10)],
    things=K_things,
    conduits=K_conduits))


# L 水培艙：兩端外門，走道兩側水培盆與太陽燈。Hydroponics bay: doors at both ends, basins and sun lamps off the aisle. 17x11.
L_things = [('HydroponicsBasin', x, z, 0) for x in (3, 5, 7, 9, 11, 13) for z in (2, 7)]
L_things += [
    ('SunLamp', 6, 1, 0), ('SunLamp', 10, 1, 0), ('SunLamp', 6, 9, 0), ('SunLamp', 10, 9, 0),
    ('OxygenPump', 1, 1, 0), ('Battery', 15, 1, 0), ('Heater', 15, 9, 0), ('DMS_EmergencyLamp', 15, 7, 1),
    ('DMS_Building_Camera', 1, 8, 3), ('DMS_CrateSmall_Ration', 1, 3, 0),
]
SECTIONS.append(Section(
    'DMSE_StationSection_L', 'L 水培艙 Hydroponics bay (17x11): outer doors west and east, basins along the aisle',
    rect(0, 0, 16, 10),
    doors=[(0, 5), (16, 5)],
    things=L_things))

# M 指揮艙：南側外門，通訊台、分析儀與資料機櫃。Command bridge: outer door south; comms console, analyzer, data racks. 15x13.
M_things = [('DMS_FacilityDataRack', x, z, 0) for x in (1, 12) for z in (4, 6, 8)]
M_things += [
    ('CommsConsole', 7, 10, 0), ('DiningChair', 7, 9, 0), ('MultiAnalyzer', 2, 10, 0),
    ('DMS_SiteServerCore', 12, 10, 0), ('DMS_MachineCabinet', 11, 11, 0), ('DMS_Turret_Sentry', 7, 5, 0),
    ('DMS_EmergencyLamp', 4, 11, 0), ('DMS_EmergencyLamp', 10, 11, 0), ('DMS_Building_Camera', 12, 1, 2),
    ('OxygenPump', 1, 1, 0), ('Battery', 13, 1, 0), ('Heater', 2, 1, 0),
]
SECTIONS.append(Section(
    'DMSE_StationSection_M', 'M 指揮艙 Command bridge (15x13): outer door south, comms console and data racks',
    rect(0, 0, 14, 12),
    doors=[(7, 0)],
    things=M_things))

# N 餐廳：西側與北側外門，內牆隔出東側廚房。Mess hall: outer doors west and north, an inner wall closes off the kitchen east. 17x11.
N_things = [('Table2x2c', x, z, 0) for x in (3, 7) for z in (2, 7)]
N_things += [('DiningChair', x, z, r) for x, r in ((2, 1), (5, 3), (6, 1), (9, 3)) for z in (2, 3, 7, 8)]
N_things += [
    ('ElectricStove', 13, 9, 0), ('Shelf', 14, 1, 0), ('DMS_CrateSmall_Ration', 15, 3, 0),
    ('DMS_CrateSmall_Ration', 15, 4, 0), ('Battery', 15, 7, 0), ('Cooler', 12, 1, 0),
    ('OxygenPump', 1, 9, 0), ('DMS_EmergencyLamp', 5, 1, 2), ('DMS_EmergencyLamp', 13, 1, 2),
    ('DMS_Building_Camera', 1, 1, 3), ('Heater', 1, 5, 0),
]
SECTIONS.append(Section(
    'DMSE_StationSection_N', 'N 餐廳 Mess hall (17x11): outer doors west and north, kitchen behind an inner wall',
    rect(0, 0, 16, 10),
    walls=[(11, z) for z in range(1, 10)],
    doors=[(0, 5), (8, 10), (11, 5)],
    things=N_things))

# O T 形樞紐：西、東、南三扇外門。T-junction: outer doors west, east and south. 13x7 corridor over a 5-wide stem.
SECTIONS.append(Section(
    'DMSE_StationSection_O', 'O T 形樞紐 T-junction (13x7): outer doors west, east and south',
    rect(0, 2, 12, 6) | rect(4, 0, 8, 2),
    doors=[(0, 4), (12, 4), (6, 0)],
    things=[
        ('DMS_Turret_Sentry', 6, 4, 0), ('DMS_EmergencyLamp', 2, 5, 0), ('DMS_EmergencyLamp', 10, 3, 2),
        ('OxygenPump', 1, 3, 0), ('Heater', 1, 5, 0), ('Battery', 10, 5, 1), ('DMS_Building_Camera', 5, 1, 3),
    ]))


def main():
    errors = []
    blocks = []
    for sec in SECTIONS:
        xml, size, floor, blocked, used = build(sec, errors)
        blocks.append(xml)
        print(f'{sec.name}: {size[0]}x{size[1]}, {len(floor)} floor cells, {len(sec.things)} things')
    if errors:
        print('\n'.join('ERROR ' + e for e in errors))
        sys.exit(1)
    header = ('<?xml version="1.0" encoding="utf-8" ?>\n'
              '<!-- 由 .source/Tools/gen_station_sections.py 產生，請改腳本再重跑。'
              'Generated by .source/Tools/gen_station_sections.py: edit the script and rerun. -->\n<Defs>\n\n')
    with open(OUT, 'w', encoding='utf-8', newline='\n') as f:
        f.write(header + '\n\n'.join(blocks) + '\n\n</Defs>\n')
    print('wrote', OUT)


if __name__ == '__main__':
    main()
