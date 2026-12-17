#!/usr/bin/env python
"""
Generator for Database/Updates/World/2026-12-11-00-Rare-Exchange.sql

The T11+ rare exchange (2026-12-11): Sunforged Filings, Sunforged Ingots, the 50 commissions and the
NPC Sunforger Vael in the prestige hub. Ids must match ZoneRareExchange.cs (FilingsWcid, IngotWcid,
CommissionSlot) and PropertyInt/PropertyBool (51103 slot, 51104 rare tier, bool 51102 RareSunforger).

Looks and the NPC body are copied with INSERT ... SELECT from existing weenies, so nothing retail is
hand-transcribed. The local world database is read (SELECT only) just to learn each table's columns.

Run:  python gen/rare_exchange_gen.py          (from Database/Updates/World)
All generated text is 7-bit ASCII (CLAUDE.md); the script asserts it.
"""
import json
import os
import re

import pymysql

CONFIG = r'C:\Scripting\ACECustom\Source\ACE.Server\bin\x64\Release\net10.0\Config.js'
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '2026-12-11-00-Rare-Exchange.sql')

FILINGS, INGOT, VAEL, STEWARD = 78782000, 78782001, 78782002, 78782003
PRISTINE_BASE, ASCENDANT_BASE = 78782009, 78782039          # + slot (1..25)

SRC_FILINGS_LOOK = 20984        # Salvaged Gold
SRC_INGOT_LOOK = 6339           # Superb Infused Pyreal Ingot
SRC_COMMISSION_LOOK = 11710     # Writ of Refuge
SRC_VENDOR = 19860004           # Moltencoat Bravetail (prestige hub vendor)

UNDERLAY_FILINGS = 0x06006E9A
UNDERLAY_INGOT = 0x06006E9D

# placement: prestige hub, beside Thalion the Lightkeeper (0x57560167 114.46,-55.99,0)
VAEL_GUID = 0x75756F50
VAEL_CELL = 0x57560167
VAEL_POS = (112.0, -56.0, 0.01)       # inside cell 0x0167 (y -59 is outside it: the NPC never spawned)
VAEL_ROT = (-0.695, 0.0, 0.0, -0.719)      # w, x, y, z - the same facing as Thalion
VAEL_VARIATION = 2                         # the hub's NPCs (Thalion, Moltencoat) are all on variation 2
# The client opens the shop when an item is dropped on a vendor and never sends a give, so Vael (who takes the gives)
# is a plain NPC and the commissions are sold by a vendor beside her.
STEWARD_GUID = 0x75756F51
STEWARD_POS = (109.5, -56.0, 0.01)         # same cell, a few steps from Vael

LOOK_DIDS = (1, 3, 6, 7, 8, 22)            # Setup, SoundTable, PaletteBase, ClothingBase, Icon, PhysicsEffectTable

SLOTS = [  # (number, name) - CommissionSlot in ZoneRareExchange.cs
    (1, 'Heavy Weapon'), (2, 'Light Weapon'), (3, 'Finesse Weapon'), (4, 'Two-Handed Weapon'),
    (5, 'Bow'), (6, 'Crossbow'), (7, 'Thrown Weapon'), (8, 'War Magic Caster'), (9, 'Void Magic Caster'),
    (10, 'Helm'), (11, 'Chest Armor'), (12, 'Upper Arm Armor'), (13, 'Lower Arm Armor'), (14, 'Gloves'),
    (15, 'Girth'), (16, 'Upper Leg Armor'), (17, 'Lower Leg Armor'), (18, 'Boots'), (19, 'Shield'),
    (20, 'Necklace'), (21, 'Ring'), (22, 'Bracelet'), (23, 'Cloak'), (24, 'Clothing'), (25, 'Trinket'),
]

# NPC tables copied whole from the vendor (string, d_i_d, bool, emote and create_list are written here instead)
NPC_COPY_TABLES = ['int', 'int64', 'float', 'attribute', 'attribute_2nd', 'skill', 'body_part', 'palette',
                   'texture_map', 'anim_part', 'spell_book']


def connect():
    s = open(CONFIG, encoding='utf-8-sig').read()
    s = re.sub(r'/\*.*?\*/', '', s, flags=re.S)
    s = re.sub(r'^\s*//.*$', '', s, flags=re.M)
    c = json.loads(s)['MySql']['World']
    return pymysql.connect(host=c['Host'], port=int(c['Port']), user=c['Username'], password=c['Password'],
                           database=c['Database'])


def q(s):
    return "'" + s.replace('\\', '\\\\').replace("'", "\\'") + "'"


def main():
    db = connect()
    cur = db.cursor()

    def cols(table):
        cur.execute("SELECT column_name FROM information_schema.columns WHERE table_schema=database() AND table_name=%s "
                    "ORDER BY ordinal_position", ('weenie_properties_' + table,))
        return [r[0] for r in cur.fetchall() if r[0] not in ('id', 'object_Id')]

    def copy(table, new, src, where=''):
        c = cols(table)
        names = ', '.join('`%s`' % x for x in c)
        return ("INSERT INTO weenie_properties_%s (object_Id, %s) SELECT %d, %s FROM weenie_properties_%s "
                "WHERE object_Id = %d%s;" % (table, names, new, names, table, src, where))

    out = []
    w = out.append
    all_ids = [FILINGS, INGOT, VAEL, STEWARD] + [PRISTINE_BASE + n for n, _ in SLOTS] + [ASCENDANT_BASE + n for n, _ in SLOTS]

    def weenie(wcid, cname, wtype):
        w("INSERT INTO weenie (class_Id, class_Name, type, last_Modified) VALUES (%d, %s, %d, NOW());" % (wcid, q(cname), wtype))

    def ints(wcid, pairs):
        w("INSERT INTO weenie_properties_int (object_Id, type, value) VALUES " +
          ', '.join('(%d, %d, %d)' % (wcid, t, v) for t, v in pairs) + ';')

    def strs(wcid, pairs):
        w("INSERT INTO weenie_properties_string (object_Id, type, value) VALUES " +
          ', '.join('(%d, %d, %s)' % (wcid, t, q(v)) for t, v in pairs) + ';')

    def dids(wcid, pairs):
        w("INSERT INTO weenie_properties_d_i_d (object_Id, type, value) VALUES " +
          ', '.join('(%d, %d, %d)' % (wcid, t, v) for t, v in pairs) + ';')

    def look(wcid, src):
        w(copy('d_i_d', wcid, src, ' AND type IN (%s)' % ', '.join(str(x) for x in LOOK_DIDS)))

    w('-- T11+ rare exchange (2026-12-11): Sunforged Filings and Ingots, 50 commissions, Sunforger Vael.')
    w('-- Generated by gen/rare_exchange_gen.py - edit the generator, not this file.')
    w('-- Ids match ZoneRareExchange.cs. Looks and the NPC body are copied from existing weenies.')
    w('')
    w('START TRANSACTION;')
    w('')
    w('-- remove an earlier copy: only these ids, and only when they are ours')
    names = {FILINGS: 'sunforgedfilings', INGOT: 'sunforgedingot', VAEL: 'sunforgervael', STEWARD: 'sunforgesteward'}
    for n, _ in SLOTS:
        names[PRISTINE_BASE + n] = 'pristinecommission%d' % n
        names[ASCENDANT_BASE + n] = 'ascendantcommission%d' % n
    w("DELETE FROM landblock_instance WHERE guid = %d AND weenie_Class_Id = %d;" % (VAEL_GUID, VAEL))
    w("DELETE FROM landblock_instance WHERE guid = %d AND weenie_Class_Id = %d;" % (STEWARD_GUID, STEWARD))
    for wcid in all_ids:
        w("DELETE FROM weenie WHERE class_Id = %d AND class_Name = %s;" % (wcid, q(names[wcid])))
    w('')

    # ---- currency ---------------------------------------------------------------------------------------------
    stack_ints = [(1, 128), (5, 0), (11, 1000), (12, 1), (13, 0), (15, 0), (16, 1), (19, 0), (93, 1044)]

    w('-- Sunforged Filings: what a rare breaks down into. Tradeable, stacks to 1000, worth nothing to a merchant.')
    weenie(FILINGS, names[FILINGS], 51)
    ints(FILINGS, stack_ints)
    strs(FILINGS, [(1, 'Sunforged Filings'), (20, 'Sunforged Filings'),
                   (14, 'Hand these to Sunforger Vael in the prestige hub to smelt them into Sunforged Ingots.'),
                   (16, 'Bright shavings of a Pristine or Ascendant item, broken down at the Sunforger\'s anvil or smashed with a Lugian Aetheria Hammer. '
                        'Three of them smelt into one Sunforged Ingot.')])
    look(FILINGS, SRC_FILINGS_LOOK)
    dids(FILINGS, [(52, UNDERLAY_FILINGS)])
    w('')

    w('-- Sunforged Ingot: the currency Sunforger Vael sells commissions for.')
    weenie(INGOT, names[INGOT], 51)
    ints(INGOT, stack_ints)
    strs(INGOT, [(1, 'Sunforged Ingot'), (20, 'Sunforged Ingots'),
                 (14, 'Spend these with the Sunforge Steward in the prestige hub on a Pristine or Ascendant commission.'),
                 (16, 'A small ingot smelted from Sunforged Filings. The Sunforge Steward accepts nothing else for a commission.')])
    look(INGOT, SRC_INGOT_LOOK)
    dids(INGOT, [(52, UNDERLAY_INGOT)])
    w('')

    # ---- commissions --------------------------------------------------------------------------------------------
    for rare, base, price, underlay in (('Pristine', PRISTINE_BASE, 1, UNDERLAY_FILINGS),
                                        ('Ascendant', ASCENDANT_BASE, 3, UNDERLAY_INGOT)):
        rare_tier = 1 if rare == 'Pristine' else 2
        w('-- %s commissions: Value is the price in Sunforged Ingots (the vendor\'s alternate currency).' % rare)
        for n, slot in SLOTS:
            wcid = base + n
            weenie(wcid, names[wcid], 51)
            ints(wcid, [(1, 128), (5, 0), (11, 100), (12, 1), (13, 0), (15, price), (16, 1), (19, price), (93, 1044),
                        (51103, n), (51104, rare_tier)])
            what = 'weapon of that skill (the weapon type is random)' if n <= 9 else 'piece'
            strs(wcid, [(1, '%s Commission: %s' % (rare, slot)), (20, '%s Commissions: %s' % (rare, slot)),
                        (14, 'Hand this to Sunforger Vael in the prestige hub to have a %s %s made at your own tier. '
                             'There is a pyreal fee.' % (rare, slot)),
                        (16, 'A signed order for one %s %s, made at the tier of whoever redeems it: a %s with every line at '
                             'its best. The lines themselves are the forge\'s choice. Tradeable.' % (rare, slot, what))])
            look(wcid, SRC_COMMISSION_LOOK)
            dids(wcid, [(52, underlay)])
        w('')

    # ---- the NPCs -----------------------------------------------------------------------------------------------
    def body(wcid, wtype):
        weenie(wcid, names[wcid], wtype)
        for t in NPC_COPY_TABLES:
            w(copy(t, wcid, SRC_VENDOR))

    def emote(wcid, category, vendor_type, msg):
        vt = 'NULL' if vendor_type is None else str(vendor_type)
        w("INSERT INTO weenie_properties_emote (object_Id, category, probability, vendor_Type) VALUES (%d, %d, 1, %s);" % (wcid, category, vt))
        w("INSERT INTO weenie_properties_emote_action (emote_Id, `order`, type, delay, extent, message) "
          "VALUES (LAST_INSERT_ID(), 0, 10, 0, 1, %s);" % q(msg))

    def place(guid, wcid, pos):
        x, y, z = pos
        aw, ax, ay, az = VAEL_ROT
        w("INSERT INTO landblock_instance (guid, weenie_Class_Id, obj_Cell_Id, origin_X, origin_Y, origin_Z, angles_W, angles_X, angles_Y, angles_Z, is_Link_Child, last_Modified, variation_Id) "
          "VALUES (%d, %d, %d, %s, %s, %s, %s, %s, %s, %s, 0, NOW(), %d);" % (guid, wcid, VAEL_CELL, x, y, z, aw, ax, ay, az, VAEL_VARIATION))

    w('-- Sunforger Vael: a plain NPC (body copied from Moltencoat Bravetail). Bool 51102 sends anything handed to her')
    w('-- to ZoneRareExchange.HandleGive: a rare to break down, Filings to smelt, a commission to redeem.')
    body(VAEL, 10)
    w(copy('d_i_d', VAEL, SRC_VENDOR, ' AND type <> 57'))
    w(copy('bool', VAEL, SRC_VENDOR))
    w("INSERT INTO weenie_properties_bool (object_Id, type, value) VALUES (%d, 51102, 1);" % VAEL)
    strs(VAEL, [(1, 'Sunforger Vael'), (5, 'Sunforger'),
                (16, 'A smith of perfect things. Hand her a Pristine or Ascendant item to break it down, Sunforged Filings '
                     'to smelt, or a commission to redeem. A Lugian Aetheria Hammer breaks rares down too.')])
    emote(VAEL, 7, None, 'Hand me a Pristine or Ascendant item and I will break it down into Sunforged Filings, '
                         'or smash it yourself with a Lugian Aetheria Hammer. '
                         'Hand me Filings and I will smelt them into Ingots. Hand me a commission and I will make it, '
                         'at your own tier, every line at its best. The Steward beside me sells commissions for Ingots.')
    w('')
    w('-- Sunforge Steward: the vendor beside Vael. Sells commissions for Sunforged Ingots, buys nothing (merchandise 0).')
    body(STEWARD, 12)
    w(copy('d_i_d', STEWARD, SRC_VENDOR, ' AND type <> 57'))
    dids(STEWARD, [(57, INGOT)])
    w(copy('bool', STEWARD, SRC_VENDOR))
    strs(STEWARD, [(1, 'Sunforge Steward'), (5, 'Steward of the Sunforge'),
                   (16, 'Keeps the order book of Sunforger Vael. Sells Pristine and Ascendant commissions for Sunforged Ingots.')])
    w("INSERT INTO weenie_properties_create_list (object_Id, destination_Type, weenie_Class_Id, stack_Size, palette, shade, try_To_Bond) VALUES " +
      ', '.join('(%d, 4, %d, -1, 0, 0, 0)' % (STEWARD, b + n) for b in (PRISTINE_BASE, ASCENDANT_BASE) for n, _ in SLOTS) + ';')
    emote(STEWARD, 2, 1, 'Every line at its best, and you choose the slot. Ingots only.')
    emote(STEWARD, 2, 4, 'Take the commission to Vael when you are ready, with her fee.')
    w('')
    w('-- placement: prestige hub, beside Thalion the Lightkeeper')
    place(VAEL_GUID, VAEL, VAEL_POS)
    place(STEWARD_GUID, STEWARD, STEWARD_POS)
    w('')
    w('-- Lugian Aetheria Hammer (stock 310148): the use text now names rares. The code hook (ZoneRareExchange.HammerWcid) does')
    w('-- the work. Hammers already in packs keep their old text.')
    w("UPDATE weenie_properties_string SET value = 'This large hammer is used to smash various colored aetheria, corrupted weapons, "
      "and Pristine or Ascendant items into chunks.' WHERE object_Id = 310148 AND type = 14;")
    w('')
    w('COMMIT;')

    text = '\n'.join(out) + '\n'      # world updates are pure LF (SqlPatchSanityTests)
    text.encode('ascii')
    with open(OUT, 'w', encoding='ascii', newline='') as f:
        f.write(text)
    print('wrote', os.path.normpath(OUT), len(out), 'lines')


if __name__ == '__main__':
    main()
