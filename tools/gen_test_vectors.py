#!/usr/bin/env python3
"""Reference implementation of the Switch 2 controller protocol pieces that
both native apps (Swift on macOS, C# on Windows) must agree on.

It writes JSON test vectors to protocol/test-vectors/. Each native test suite
replays them, so the two implementations cannot drift apart. Byte layouts are
documented in docs/PROTOCOL.md; the sources for each one are cited there.

Run:  python3 tools/gen_test_vectors.py
"""
import json
import math
import os
import struct
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "protocol", "test-vectors")

# --------------------------------------------------------------------------
# Raw Switch 2 button bits (input report 0x05, u32 LE at offset 0x04)
# --------------------------------------------------------------------------
SW = {
    "Y": 0x00000001, "X": 0x00000002, "B": 0x00000004, "A": 0x00000008,
    "SR_R": 0x00000010, "SL_R": 0x00000020, "R": 0x00000040, "ZR": 0x00000080,
    "Minus": 0x00000100, "Plus": 0x00000200, "RStick": 0x00000400, "LStick": 0x00000800,
    "Home": 0x00001000, "Capture": 0x00002000, "C": 0x00004000,
    "Down": 0x00010000, "Up": 0x00020000, "Right": 0x00040000, "Left": 0x00080000,
    "SR_L": 0x00100000, "SL_L": 0x00200000, "L": 0x00400000, "ZL": 0x00800000,
    "GR": 0x01000000, "GL": 0x02000000,
}

# Normalised (positional, Xbox-like) pad buttons shared by every output.
PAD = {
    "south": 1 << 0, "east": 1 << 1, "west": 1 << 2, "north": 1 << 3,
    "lb": 1 << 4, "rb": 1 << 5, "back": 1 << 6, "start": 1 << 7,
    "guide": 1 << 8, "ls": 1 << 9, "rs": 1 << 10,
    "up": 1 << 11, "down": 1 << 12, "left": 1 << 13, "right": 1 << 14,
    "share": 1 << 15, "c": 1 << 16, "gl": 1 << 17, "gr": 1 << 18,
}


def hx(b):
    return bytes(b).hex()


def pack_stick(x, y):
    v = (x & 0xFFF) | ((y & 0xFFF) << 12)
    return bytes([v & 0xFF, (v >> 8) & 0xFF, (v >> 16) & 0xFF])


def unpack_stick(b):
    v = b[0] | (b[1] << 8) | (b[2] << 16)
    return v & 0xFFF, (v >> 12) & 0xFFF


# --------------------------------------------------------------------------
# Commands (8-byte header: id, 0x91, transport 0x01=BLE, sub, 0, len, 0, 0)
# --------------------------------------------------------------------------
def command(cmd, sub, data=b"", transport=0x01):
    return bytes([cmd, 0x91, transport, sub, 0x00, len(data), 0x00, 0x00]) + bytes(data)


def commands_vectors():
    v = []
    v.append({"name": "player_leds_p1", "bytes": hx(command(0x09, 0x07, bytes([0x01, 0, 0, 0, 0, 0, 0, 0])))})
    v.append({"name": "player_leds_p4", "bytes": hx(command(0x09, 0x07, bytes([0x0F, 0, 0, 0, 0, 0, 0, 0])))})
    v.append({"name": "feature_mask_joycon", "bytes": hx(command(0x0C, 0x02, bytes([0x37, 0, 0, 0])))})
    v.append({"name": "feature_enable_joycon", "bytes": hx(command(0x0C, 0x04, bytes([0x37, 0, 0, 0])))})
    v.append({"name": "feature_mask_pro", "bytes": hx(command(0x0C, 0x02, bytes([0x2F, 0, 0, 0])))})
    v.append({"name": "vibration_sample_connect", "bytes": hx(command(0x0A, 0x02, bytes([0x03, 0, 0, 0])))})
    addr = struct.pack("<I", 0x13000)
    v.append({"name": "memory_read_info", "bytes": hx(command(0x02, 0x04, bytes([0x40, 0x7E, 0, 0]) + addr))})
    addr = struct.pack("<I", 0x130A8)
    v.append({"name": "memory_read_stick1", "bytes": hx(command(0x02, 0x04, bytes([0x09, 0x7E, 0, 0]) + addr))})
    mac_le = bytes([0x66, 0x55, 0x44, 0x33, 0x22, 0x11])  # host 11:22:33:44:55:66
    v.append({"name": "pair_set_address", "host": "11:22:33:44:55:66",
              "bytes": hx(command(0x15, 0x01, bytes([0x00, 0x02]) + mac_le + mac_le))})
    return v


# --------------------------------------------------------------------------
# Advertisement (manufacturer data for company 0x0553, company id stripped)
# --------------------------------------------------------------------------
def adv_vectors():
    # From ndeadly/switch2_controller_research bluetooth_interface.md (Pro 2),
    # with the company id (53 05) removed, plus Joy-Con variants.
    std = bytes.fromhex("0100037e05692000010000000000000000000f00000000000000")
    rec = bytes.fromhex("0100037e05692000010000" + "5f1185ebf148" + "0f00000000000000")
    wake = bytes.fromhex("0100037e05692000010081" + "5f1185ebf148" + "0f00000000000000")
    jcl = bytes.fromhex("0100037e05672000010000000000000000000f00000000000000")
    jcr_rec = bytes.fromhex("0100037e05662000010000" + "09a79a55e298" + "0f00000000000000")
    junk = bytes.fromhex("0100037e05ff7f00010000000000000000000f")
    return [
        {"name": "pro_pairing", "data": hx(std), "valid": True, "product_id": 0x2069, "pairing": True, "wake": False, "host": None},
        {"name": "pro_reconnect", "data": hx(rec), "valid": True, "product_id": 0x2069, "pairing": False, "wake": False, "host": "48:F1:EB:85:11:5F"},
        {"name": "pro_wake_console", "data": hx(wake), "valid": True, "product_id": 0x2069, "pairing": False, "wake": True, "host": "48:F1:EB:85:11:5F"},
        {"name": "joycon_l_pairing", "data": hx(jcl), "valid": True, "product_id": 0x2067, "pairing": True, "wake": False, "host": None},
        {"name": "joycon_r_reconnect", "data": hx(jcr_rec), "valid": True, "product_id": 0x2066, "pairing": False, "wake": False, "host": "98:E2:55:9A:A7:09"},
        {"name": "unknown_product", "data": hx(junk), "valid": False},
        {"name": "too_short", "data": "0100037e05", "valid": False},
    ]


# --------------------------------------------------------------------------
# Memory read responses captured from a real Joy-Con 2 (R) talking to a
# Switch 2 console (ndeadly captures, btle_joycon2_pairing_decrypted.pcapng)
# --------------------------------------------------------------------------
INFO_RESPONSE = bytes.fromhex(
    "020101041078000040000000003001000100484357313130303134373633393800007e056620010802323232aaaaaaff8c5f323232ffffffffffffffffffffffffffffffffffffffffffffffffffffff")
FACTORY_RESPONSE = bytes.fromhex(
    "0201010410780000400000008030010002accaaa533555933009933009d2200dd2200dccacd9ccacd9d4422dd4422d8ff4488ff4480fffff149882a3b4499b944bffffffffffffffffffffffffffffff")
USER_CAL_RESPONSE = bytes.fromhex(
    "02010104107800004000000040c01f00ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff")


def parse_memory_response(r):
    assert r[0] == 0x02 and r[1] == 0x01 and r[3] == 0x04
    payload = r[8:]
    length = payload[0]
    address = struct.unpack_from("<I", payload, 4)[0]
    return address, payload[8:8 + length]


def calibration(b):
    c = unpack_stick(b[0:3])
    above = unpack_stick(b[3:6])
    below = unpack_stick(b[6:9])
    return {"center": list(c), "above": list(above), "below": list(below)}


def normalize_axis(raw, center, above, below):
    d = raw - center
    if d > 0:
        val = d / above if above > 0 else 0.0
    else:
        val = d / below if below > 0 else 0.0
    return max(-1.0, min(1.0, val))


def memory_vectors():
    addr, info = parse_memory_response(INFO_RESPONSE)
    assert addr == 0x13000
    serial = info[2:18].split(b"\x00")[0].decode("ascii")
    addr2, factory = parse_memory_response(FACTORY_RESPONSE)
    assert addr2 == 0x13080
    stick1 = factory[0x28:0x28 + 9]
    cal = calibration(stick1)
    samples = []
    for raw in [(cal["center"][0], cal["center"][1]),
                (cal["center"][0] + cal["above"][0], cal["center"][1] - cal["below"][1]),
                (cal["center"][0] - cal["below"][0] // 2, cal["center"][1] + cal["above"][1] // 2),
                (4095, 0)]:
        samples.append({"raw": list(raw),
                        "normalized": [normalize_axis(raw[0], cal["center"][0], cal["above"][0], cal["below"][0]),
                                       normalize_axis(raw[1], cal["center"][1], cal["above"][1], cal["below"][1])]})
    addr3, user = parse_memory_response(USER_CAL_RESPONSE)
    return {
        "device_info": {
            "response": hx(INFO_RESPONSE), "address": addr, "serial": serial,
            "vendor_id": struct.unpack_from("<H", info, 0x12)[0],
            "product_id": struct.unpack_from("<H", info, 0x14)[0],
            "body_color": hx(info[0x19:0x1C]), "button_color": hx(info[0x1C:0x1F]),
            "highlight_color": hx(info[0x1F:0x22]), "grip_color": hx(info[0x22:0x25]),
        },
        "factory_block": {
            "response": hx(FACTORY_RESPONSE), "address": addr2,
            "stick1_offset": 0x28, "stick1": hx(stick1), "calibration": cal, "samples": samples,
        },
        "user_calibration_unset": {"response": hx(USER_CAL_RESPONSE), "address": addr3, "is_blank": all(x == 0xFF for x in user[:3])},
    }


# --------------------------------------------------------------------------
# Input report 0x05 (common report, GATT ab7de9be-...-7fd2)
# --------------------------------------------------------------------------
def build_report(counter, buttons, lstick, rstick, mouse=(0, 0, 0, 0), mag=(0, 0, 0), mv=3650,
                 charge=0x20, current=0, ts=0, temp=0, accel=(0, 0, 0), gyro=(0, 0, 0), triggers=(0, 0),
                 length=0x3F):
    b = bytearray(length)
    struct.pack_into("<I", b, 0x00, counter)
    struct.pack_into("<I", b, 0x04, buttons)
    b[0x0A:0x0D] = pack_stick(*lstick)
    b[0x0D:0x10] = pack_stick(*rstick)
    struct.pack_into("<HHHH", b, 0x10, *mouse)
    struct.pack_into("<hhh", b, 0x19, *mag)
    struct.pack_into("<H", b, 0x1F, mv)
    b[0x21] = charge
    struct.pack_into("<h", b, 0x22, current)
    b[0x29] = 0x01
    struct.pack_into("<I", b, 0x2A, ts)
    struct.pack_into("<h", b, 0x2E, temp)
    struct.pack_into("<hhh", b, 0x30, *accel)
    struct.pack_into("<hhh", b, 0x36, *gyro)
    if length > 0x3D:
        b[0x3C], b[0x3D] = triggers
    return bytes(b)


def report_vectors():
    out = []
    r = build_report(0x00012345, SW["A"] | SW["ZR"] | SW["Up"] | SW["GL"], (2100, 1900), (3000, 1000),
                     mouse=(65530, 12, 2365, 151), mag=(-120, 45, 300), mv=3685, charge=0x34, current=-210,
                     ts=123456789, temp=254, accel=(10, -4096, 300), gyro=(-33, 1500, 7), triggers=(31, 220))
    out.append({"name": "pro_full", "data": hx(r), "expect": {
        "counter": 0x00012345, "buttons": SW["A"] | SW["ZR"] | SW["Up"] | SW["GL"],
        "left_stick": [2100, 1900], "right_stick": [3000, 1000],
        "mouse": [65530, 12, 2365, 151], "mag": [-120, 45, 300], "battery_mv": 3685,
        "charge_state": 0x34, "battery_current": -210, "motion_timestamp": 123456789,
        "temperature_raw": 254, "accel": [10, -4096, 300], "gyro": [-33, 1500, 7], "triggers": [31, 220]}})
    r = build_report(7, 0, (2048, 2048), (2048, 2048), length=0x3C)
    out.append({"name": "short_no_triggers", "data": hx(r), "expect": {
        "counter": 7, "buttons": 0, "left_stick": [2048, 2048], "right_stick": [2048, 2048],
        "mouse": [0, 0, 0, 0], "mag": [0, 0, 0], "battery_mv": 3650, "charge_state": 0x20,
        "battery_current": 0, "motion_timestamp": 0, "temperature_raw": 0, "accel": [0, 0, 0],
        "gyro": [0, 0, 0], "triggers": [0, 0]}})
    out.append({"name": "too_short", "data": hx(r[:0x30]), "expect": None})
    return out


# --------------------------------------------------------------------------
# Mapping: raw controller(s) -> normalised pad state
# --------------------------------------------------------------------------
def pad_bits(names):
    v = 0
    for n in names:
        v |= PAD[n]
    return v


def sw_bits(names):
    v = 0
    for n in names:
        v |= SW[n]
    return v


def mapping_vectors():
    # Calibration used by every mapping vector: centre 2048, spans 1000.
    cases = []
    cases.append({"name": "pro_positional", "mode": "pro",
                  "reports": {"main": {"buttons": sw_bits(["B", "A", "Y", "X", "L", "ZR", "Minus", "Home", "Capture", "LStick", "Up", "Right", "C", "GL"]),
                                       "left_stick": [2548, 2048], "right_stick": [2048, 1548]}},
                  "expect": {"buttons": pad_bits(["south", "east", "west", "north", "lb", "back", "guide", "share", "ls", "up", "right", "c", "gl"]),
                             "left_stick": [0.5, 0.0], "right_stick": [0.0, -0.5], "triggers": [0.0, 1.0]}})
    cases.append({"name": "dual_joycons", "mode": "dual",
                  "reports": {"left": {"buttons": sw_bits(["ZL", "Minus", "Down", "Capture", "LStick", "SL_L"]), "left_stick": [2048, 3048], "right_stick": [0, 0]},
                              "right": {"buttons": sw_bits(["A", "R", "Plus", "Home", "RStick", "C", "SR_R"]), "left_stick": [0, 0], "right_stick": [1048, 2048]}},
                  "expect": {"buttons": pad_bits(["back", "down", "share", "ls", "east", "rb", "start", "guide", "rs", "c"]),
                             "left_stick": [0.0, 1.0], "right_stick": [-1.0, 0.0], "triggers": [1.0, 0.0]}})
    # Left Joy-Con alone, sideways: stick pushed toward the device's top
    # (raw +y) points to the player's left; d-pad becomes face buttons.
    cases.append({"name": "single_left_sideways", "mode": "single_left",
                  "reports": {"left": {"buttons": sw_bits(["Up", "Left", "SL_L", "SR_L", "Minus", "LStick"]), "left_stick": [2048, 3048], "right_stick": [0, 0]}},
                  "expect": {"buttons": pad_bits(["west", "south", "lb", "rb", "start", "ls"]),
                             "left_stick": [-1.0, 0.0], "right_stick": [0.0, 0.0], "triggers": [0.0, 0.0]}})
    cases.append({"name": "single_right_sideways", "mode": "single_right",
                  "reports": {"right": {"buttons": sw_bits(["X", "A", "SL_R", "Plus", "Home", "RStick"]), "left_stick": [0, 0], "right_stick": [3048, 2048]}},
                  "expect": {"buttons": pad_bits(["east", "south", "lb", "start", "guide", "ls"]),
                             "left_stick": [0.0, -1.0], "right_stick": [0.0, 0.0], "triggers": [0.0, 0.0]}})
    return {"calibration": {"center": [2048, 2048], "above": [1000, 1000], "below": [1000, 1000]}, "cases": cases}


# --------------------------------------------------------------------------
# Stick shaping (radial dead zone + outer rim)
# --------------------------------------------------------------------------
def shape(x, y, dz, rim):
    m = math.hypot(x, y)
    if m <= dz or m == 0:
        return 0.0, 0.0
    s = min(1.0, (m - dz) / (1.0 - dz - rim))
    return x / m * s, y / m * s


def shaping_vectors():
    out = []
    for (x, y) in [(0.0, 0.0), (0.05, 0.0), (0.5, 0.0), (0.0, -0.95), (0.6, 0.6), (-1.0, 0.0)]:
        sx, sy = shape(x, y, 0.08, 0.10)
        out.append({"in": [x, y], "dead_zone": 0.08, "rim": 0.10, "out": [sx, sy]})
    return out


# --------------------------------------------------------------------------
# HD rumble (SDL_hidapi_switch2.c EncodeHDRumble)
# --------------------------------------------------------------------------
def encode_hd(hf, ha, lf, la):
    """ha/la are 16-bit amplitudes like SDL; only the top 10 bits survive."""
    return bytes([
        hf & 0xFF,
        ((ha >> 4) & 0xFC) | ((hf >> 8) & 0x03),
        ((ha >> 12) | (lf << 4)) & 0xFF,
        (la & 0xC0) | ((lf >> 4) & 0x3F),
        (la >> 8) & 0xFF,
    ])


def rumble_amp16(strength):
    """Game strength 0..1 -> SDL-style 16-bit amplitude, capped at 29000."""
    return int(round(max(0.0, min(1.0, strength)) * 29000))


def rumble_packet(seq, low, high, model):
    sub = encode_hd(0x187, rumble_amp16(high), 0x112, rumble_amp16(low))
    group = bytes([0x50 | (seq & 0x0F)]) + sub * 3
    payload = bytes([0x00]) + group
    if model == "pro":
        payload += group
    return payload


def rumble_vectors():
    subs = []
    for (hf, ha, lf, la) in [(0x187, 0, 0x112, 0), (0x187, 29000, 0x112, 29000), (0x187, 12345, 0x112, 6000), (0x1FF, 65535, 0x3FF, 65535)]:
        subs.append({"hf": hf, "ha": ha, "lf": lf, "la": la, "bytes": hx(encode_hd(hf, ha, lf, la))})
    packets = [
        {"seq": 0, "low": 0.0, "high": 0.0, "model": "joycon", "bytes": hx(rumble_packet(0, 0.0, 0.0, "joycon"))},
        {"seq": 17, "low": 1.0, "high": 0.25, "model": "joycon", "bytes": hx(rumble_packet(17, 1.0, 0.25, "joycon"))},
        {"seq": 3, "low": 0.5, "high": 0.5, "model": "pro", "bytes": hx(rumble_packet(3, 0.5, 0.5, "pro"))},
    ]
    return {"subframes": subs, "packets": packets}


# --------------------------------------------------------------------------
# Xbox Wireless (BLE, 045E:0B13) HID input report 0x01, payload only
# --------------------------------------------------------------------------
XBOX_BTN13 = {"south": 0x01, "east": 0x02, "west": 0x08, "north": 0x10, "lb": 0x40, "rb": 0x80}
XBOX_BTN14 = {"back": 0x04, "start": 0x08, "guide": 0x10, "ls": 0x20, "rs": 0x40}


def axis_u16(v, invert=False):
    v = max(-1.0, min(1.0, v))
    if invert:
        v = -v
    return max(0, min(65535, int(round(32768 + v * 32767))))


def hat(buttons):
    up, down, left, right = (buttons & PAD["up"]) != 0, (buttons & PAD["down"]) != 0, (buttons & PAD["left"]) != 0, (buttons & PAD["right"]) != 0
    if up and down:
        up = down = False
    if left and right:
        left = right = False
    table = {(True, False, False, False): 1, (True, False, False, True): 2, (False, False, False, True): 3,
             (False, True, False, True): 4, (False, True, False, False): 5, (False, True, True, False): 6,
             (False, False, True, False): 7, (True, False, True, False): 8}
    return table.get((up, down, left, right), 0)


def xbox_report(state):
    b = bytearray(16)
    struct.pack_into("<HHHH", b, 0, axis_u16(state["lx"]), axis_u16(state["ly"], True), axis_u16(state["rx"]), axis_u16(state["ry"], True))
    struct.pack_into("<HH", b, 8, int(round(max(0.0, min(1.0, state["lt"])) * 1023)), int(round(max(0.0, min(1.0, state["rt"])) * 1023)))
    btn = state["buttons"]
    b[12] = hat(btn)
    for k, m in XBOX_BTN13.items():
        if btn & PAD[k]:
            b[13] |= m
    for k, m in XBOX_BTN14.items():
        if btn & PAD[k]:
            b[14] |= m
    if btn & PAD["share"]:
        b[15] |= 0x01
    return bytes(b)


def xbox_vectors():
    states = [
        {"name": "neutral", "buttons": 0, "lx": 0.0, "ly": 0.0, "rx": 0.0, "ry": 0.0, "lt": 0.0, "rt": 0.0},
        {"name": "everything", "buttons": pad_bits(["south", "east", "west", "north", "lb", "rb", "back", "start", "guide", "ls", "rs", "share", "up", "right"]),
         "lx": 1.0, "ly": 1.0, "rx": -1.0, "ry": -1.0, "lt": 1.0, "rt": 0.5},
        {"name": "dpad_down_left", "buttons": pad_bits(["down", "left"]), "lx": -0.25, "ly": 0.75, "rx": 0.1, "ry": -0.3, "lt": 0.2, "rt": 0.0},
    ]
    return [{"state": s, "bytes": hx(xbox_report(s))} for s in states]


def xbox_rumble_vectors():
    # Output report 0x03: [enable, lt, rt, strong, weak, duration, delay, repeat] (0..100)
    return [
        {"report": "0f00006432ff00eb", "strong": 1.0, "weak": 0.5},
        {"report": "0f00000000ff00eb", "strong": 0.0, "weak": 0.0},
        {"report": "0300001900ff0000", "strong": 0.25, "weak": 0.0},
    ]


# --------------------------------------------------------------------------
# DSU / cemuhook pad data packet (100 bytes)
# --------------------------------------------------------------------------
DSU_B1 = {"left": 0x80, "down": 0x40, "right": 0x20, "up": 0x10, "start": 0x08, "rs": 0x04, "ls": 0x02, "back": 0x01}
DSU_B2 = {"west": 0x80, "south": 0x40, "east": 0x20, "north": 0x10, "rb": 0x08, "lb": 0x04}


def stick_u8(v):
    return max(0, min(255, int(round(128 + max(-1.0, min(1.0, v)) * 127))))


def dsu_pad_packet(server_id, slot, mac, battery, packet_no, state, ts_us, accel, gyro):
    b = bytearray(100)
    b[0:4] = b"DSUS"
    struct.pack_into("<HHII", b, 4, 1001, 100 - 16, 0, server_id)
    struct.pack_into("<I", b, 16, 0x100002)
    b[20] = slot
    b[21] = 2  # connected
    b[22] = 2  # full gyro
    b[23] = 2  # bluetooth
    b[24:30] = mac
    b[30] = battery
    b[31] = 1  # is connected
    struct.pack_into("<I", b, 32, packet_no)
    btn = state["buttons"]
    b1 = 0
    for k, m in DSU_B1.items():
        if btn & PAD[k]:
            b1 |= m
    b2 = 0
    for k, m in DSU_B2.items():
        if btn & PAD[k]:
            b2 |= m
    if state["rt"] > 0.5:
        b2 |= 0x02
    if state["lt"] > 0.5:
        b2 |= 0x01
    b[36] = b1
    b[37] = b2
    b[38] = 1 if btn & PAD["guide"] else 0
    b[39] = 1 if btn & PAD["share"] else 0
    b[40] = stick_u8(state["lx"])
    b[41] = stick_u8(state["ly"])
    b[42] = stick_u8(state["rx"])
    b[43] = stick_u8(state["ry"])
    analog = [("left", None), ("down", None), ("right", None), ("up", None), ("west", None), ("south", None),
              ("east", None), ("north", None), ("rb", None), ("lb", None)]
    for i, (k, _) in enumerate(analog):
        b[44 + i] = 0xFF if btn & PAD[k] else 0
    b[54] = int(round(max(0.0, min(1.0, state["rt"])) * 255))
    b[55] = int(round(max(0.0, min(1.0, state["lt"])) * 255))
    # 56..67 two touch slots, zero
    struct.pack_into("<Q", b, 68, ts_us)
    struct.pack_into("<ffffff", b, 76, *accel, *gyro)
    crc = zlib.crc32(bytes(b)) & 0xFFFFFFFF
    struct.pack_into("<I", b, 8, crc)
    return bytes(b)


def motion_to_dsu(accel_raw, gyro_raw):
    """Switch 2 IMU raw -> cemuhook frame (signs verified with Dolphin by joycon2android)."""
    a = 1.0 / 4096.0
    g = 2000.0 / 32768.0
    ax, ay, az = accel_raw
    gx, gy, gz = gyro_raw
    accel = (-ax * a, -az * a, ay * a)
    gyro = (gx * g, -gz * g, gy * g)  # pitch, yaw, roll
    return accel, gyro


def f32(x):
    return struct.unpack("<f", struct.pack("<f", x))[0]


def dsu_vectors():
    state = {"buttons": pad_bits(["south", "north", "lb", "start", "guide", "up", "ls"]), "lx": 0.5, "ly": -1.0, "rx": 0.0, "ry": 0.25, "lt": 1.0, "rt": 0.0}
    accel, gyro = motion_to_dsu((10, -4096, 300), (-33, 1500, 7))
    mac = bytes.fromhex("98e2559aa709")
    pkt = dsu_pad_packet(0x4A433243, 1, mac, 0x05, 42, state, 987654321, accel, gyro)
    return {
        "motion": {"accel_raw": [10, -4096, 300], "gyro_raw": [-33, 1500, 7],
                   "accel_g": [f32(x) for x in accel], "gyro_dps": [f32(x) for x in gyro]},
        "pad_packet": {"server_id": 0x4A433243, "slot": 1, "mac": hx(mac), "battery": 5, "packet_number": 42,
                       "timestamp_us": 987654321, "state": state, "accel": list(accel), "gyro": list(gyro), "bytes": hx(pkt)},
        "crc_check": {"note": "CRC32 (zlib) over the whole packet with bytes 8..11 zeroed"},
    }


def main():
    os.makedirs(OUT, exist_ok=True)
    files = {
        "commands.json": commands_vectors(),
        "advertisements.json": adv_vectors(),
        "memory.json": memory_vectors(),
        "input-reports.json": report_vectors(),
        "mapping.json": mapping_vectors(),
        "stick-shaping.json": shaping_vectors(),
        "rumble.json": rumble_vectors(),
        "xbox-ble.json": {"input": xbox_vectors(), "rumble": xbox_rumble_vectors()},
        "dsu.json": dsu_vectors(),
        "buttons.json": {"switch2": SW, "pad": PAD},
    }
    for name, data in files.items():
        with open(os.path.join(OUT, name), "w") as f:
            json.dump(data, f, indent=2, sort_keys=True)
            f.write("\n")
        print("wrote", name)


if __name__ == "__main__":
    main()
