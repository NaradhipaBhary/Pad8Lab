#!/usr/bin/env python3
"""Run the patched TC32 paths from the assembled images, with modeled I/O."""

import argparse
import json
from pathlib import Path
import struct
import zlib

from build import BASE, branch_target, read_at, sha256


TC32_TO_THUMB = (4, 5, 8, 9, 7, 6, 0xB, 0xA, 0xE, 0xF, 2, 3, 0xD, 0xC, 1, 0)
STOP = 0x100000
MASK = 0xFFFFFFFF
DMA = 0x844100
SETUP = 0x842DF4
RX_PERCENT = 0x842E1C


class Machine:
    """Instruction subset used by the hooks and the stock code under test."""

    def __init__(self, image, ram_end):
        self.image = image
        self.ram_end = ram_end
        self.memory = {}
        self.fifo = []
        self.stubs = {}

    def read(self, address, size=1):
        if 0 <= address < self.ram_end:
            data = read_at(self.image, address + BASE, size)
        elif BASE <= address < BASE + len(self.image):
            data = read_at(self.image, address, size)
        else:
            data = bytes(self.memory.get(address + offset, 0) for offset in range(size))
        return int.from_bytes(data, "little")

    def write(self, address, value, size=1):
        assert 0x800000 <= address < 0x845000, f"unexpected write {address:#x}"
        if address == 0x800101:
            assert size == 1
            self.fifo.append(value & 0xFF)
        for offset in range(size):
            self.memory[address + offset] = value >> (8 * offset) & 0xFF

    def copy(self, target, source, size):
        for offset in range(size):
            self.write(target + offset, self.read(source + offset))

    def run(self, start, registers=None, end=STOP):
        r = [0] * 16
        r[13], r[14] = 0x844000, STOP | 1
        for index, value in (registers or {}).items():
            r[index] = value
        original_stack = r[13]
        n = z = c = False

        def flags(value):
            nonlocal n, z
            value &= MASK
            n, z = value >= 0x80000000, value == 0
            return value

        def compare(left, right):
            nonlocal c
            c = left >= right
            return flags(left - right)

        pc = start
        for _ in range(2000):
            if pc == end:
                assert r[13] == original_stack, f"stack imbalance at {pc:#x}"
                return r
            if pc in self.stubs:
                self.stubs[pc](r)
                pc = r[14] & ~1
                continue
            word = self.read(pc, 2)
            instruction = TC32_TO_THUMB[word >> 12] << 12 | word & 0xFFF
            low, mid, high = instruction & 7, instruction >> 3 & 7, instruction >> 6 & 7
            imm = instruction & 0xFF
            group = instruction >> 11
            following = pc + 2
            if group in (0, 1):
                shift = instruction >> 6 & 31
                r[low] = flags(r[mid] << shift if group == 0 else r[mid] >> (shift or 32))
            elif instruction >> 11 == 3:
                right = high if instruction & 0x400 else r[high]
                r[low] = compare(r[mid], right) if instruction & 0x200 else flags(r[mid] + right)
            elif group in (4, 5, 6, 7):
                reg = instruction >> 8 & 7
                if group == 4:
                    r[reg] = flags(imm)
                elif group == 5:
                    compare(r[reg], imm)
                elif group == 6:
                    r[reg] = flags(r[reg] + imm)
                else:
                    r[reg] = compare(r[reg], imm)
            elif instruction >> 10 == 0x10:
                op = instruction >> 6 & 15
                if op == 0:
                    r[low] = flags(r[low] & r[mid])
                elif op == 10:
                    compare(r[low], r[mid])
                elif op == 12:
                    r[low] = flags(r[low] | r[mid])
                else:
                    raise AssertionError(f"ALU {op} at {pc:#x}")
            elif instruction & 0xFF00 == 0x4600:
                r[low | (instruction >> 4 & 8)] = r[instruction >> 3 & 15]
            elif instruction & 0xFF87 == 0x4700:
                following = r[instruction >> 3 & 15] & ~1
            elif group == 9:
                r[instruction >> 8 & 7] = self.read(((pc + 4) & ~3) + 4 * imm, 4)
            elif instruction & 0xFE00 == 0x5C00:
                r[low] = self.read(r[mid] + r[high])
            elif group in (12, 13, 14, 15, 16, 17):
                size = {6: 4, 7: 1, 8: 2}[group >> 1]
                address = r[mid] + (instruction >> 6 & 31) * size
                if group & 1:
                    r[low] = self.read(address, size)
                else:
                    self.write(address, r[low], size)
            elif instruction & 0xFF00 == 0xB000:
                r[13] += (-4 if instruction & 0x80 else 4) * (instruction & 127)
            elif instruction & 0xFE00 == 0xB400:
                pushed = [i for i in range(8) if imm & (1 << i)]
                for index in reversed(pushed + ([14] if instruction & 256 else [])):
                    r[13] -= 4
                    self.write(r[13], r[index], 4)
            elif instruction & 0xFE00 == 0xBC00:
                popped = [i for i in range(8) if imm & (1 << i)]
                for index in popped + ([15] if instruction & 256 else []):
                    r[index] = self.read(r[13], 4)
                    r[13] += 4
                    if index == 15:
                        following = r[index] & ~1
            elif instruction >> 12 == 13:
                condition = instruction >> 8 & 15
                take = {0: z, 1: not z, 2: c, 3: not c, 4: n, 5: not n, 8: c and not z, 9: not c or z}
                if take[condition]:
                    following = pc + 4 + 2 * (imm - 2 * (imm & 128))
            elif group == 28:
                offset = instruction & 0x7FF
                following = pc + 4 + 2 * (offset - 2 * (offset & 0x400))
            elif group == 30:
                code = struct.pack("<HH", word, self.read(pc + 2, 2))
                r[14], following = (pc + 4) | 1, branch_target(pc, code)
            else:
                raise AssertionError(f"instruction {word:#06x} at {pc:#x}")
            pc = following
        raise AssertionError("instruction limit exceeded")


def transmit(image, frame_type, diagnostic, percentage):
    machine = Machine(image, 0x2500)
    source = 0x843980
    prefix = bytes((frame_type, *range(1, 17)))
    prefix += bytes((sum(prefix) & 255, 0x5A, 0xA5))
    for offset, value in enumerate(prefix):
        machine.write(source + offset, value)
    machine.write(0x843468, diagnostic)
    machine.write(0x843415, percentage)
    machine.write(0x843487, 0x39)
    frames, calls = [], []

    def estimate(registers):
        calls.append("estimator")
        registers[0] = 50

    def send(registers):
        address = registers[0]
        frames.append(bytes(machine.read(address + index) for index in range(5 + machine.read(address + 4))))

    machine.stubs = {0x1040C: lambda r: machine.copy(*r[:3]), 0xB5A8: estimate, 0x16D4: send}
    machine.run(0xDD78, {4: 0x404, 5: 0x505, 6: 0x606})
    assert len(frames) == 1 and frames[0][5:23] == prefix[:18]
    return frames[0], calls


def receive(machine, frame):
    for offset, value in enumerate(frame):
        machine.write(DMA + offset, value)
    machine.stubs[0x9B3C] = lambda r: machine.copy(*r[:3])
    machine.run(0x0BB0, {1: DMA + 5, 4: DMA, 5: 0x842E39, 6: 0}, end=0x0C36)


def feature(machine, *, request=1, value=0x0301, index=2, length=2, phase=0, mode=0):
    setup = struct.pack("<BBHHH", 0xA1, request, value, index, length)
    for offset, byte in enumerate(setup):
        machine.write(SETUP + offset, byte)
    machine.write(0x842C54, mode)
    machine.fifo.clear()
    regs = {0: phase, 4: 0x404, 5: 0x505, 6: 0x606, 7: 0x707}
    result = machine.run(0x8648, regs)
    assert result[4:8] == list(regs.values())[1:]
    assert machine.read(0x842DEA, 2) == 0 and machine.read(0x842DF0, 4) == 0
    return bytes(machine.fifo)


def verify(directory, original_controller, original_receiver):
    manifest = json.loads((directory / "manifest.json").read_text(encoding="utf-8"))
    def verified_image(name, original):
        record = manifest["images"][name]
        image = (directory / record["filename"]).read_bytes()
        assert len(image) == record["size"] and sha256(image) == record["sha256"]
        assert zlib.crc32(image) == int(record["crc32"], 16)
        if "declaredSize" in record:
            size, = struct.unpack_from("<I", image, 0x18)
            assert size == record["declaredSize"] and zlib.crc32(image[:size]) == int(record["declaredCrc32"], 16)
        assert sha256(original) == record["inputSha256"]
        restored = bytearray(image)
        for edit in record["edits"]:
            offset = int(edit["address"], 16) - BASE
            end = offset + edit["length"]
            assert image[offset:end] == bytes.fromhex(edit["after"])
            restored[offset:end] = bytes.fromhex(edit["before"])
        assert restored == original
        return image

    tx = verified_image("controller-1.09", original_controller)
    rx = verified_image("receiver-1.00", original_receiver)

    machine = Machine(rx, 0x2300)
    legacy = Machine(original_receiver, 0x2300)
    assert feature(machine) == b"\x01\xff"
    for frame_type in (0x90, 0x8D):
        for percentage in range(1, 101):
            original, original_calls = transmit(original_controller, frame_type, 0, percentage)
            frame, calls = transmit(tx, frame_type, 0, percentage)
            assert not original_calls and not calls
            assert frame[:5] == bytes((23, 0, 0, 0, 22)) and frame[5:23] == original[5:23]
            assert frame[23:25] == bytes((0x39, percentage))
            receive(machine, frame)
            assert feature(machine) == bytes((1, percentage))
            receive(legacy, frame)
            assert legacy.read(RX_PERCENT) == 0
            assert all(legacy.read(0x843004 + n) == machine.read(0x843004 + n) for n in range(18))
        receive(machine, original)
        assert feature(machine) == b"\x01\xff"
    frame, calls = transmit(tx, 0x8E, 1, 77)
    assert calls == ["estimator"] and frame == transmit(original_controller, 0x8E, 1, 77)[0]
    receive(machine, frame)
    assert feature(machine, length=1) == b"\x01"
    assert feature(machine, length=0) == b""
    assert feature(machine, length=64) == b"\x01\x32"
    assert feature(machine, phase=1) == b""
    for options in ({"request": 2}, {"value": 0x0302}, {"value": 0x0101}, {"index": 1}, {"index": 0x102}, {"mode": 4}):
        assert feature(machine, **options) == feature(legacy, **options)
    frame, _ = transmit(tx, 0x8F, 0, 80)
    assert frame == transmit(original_controller, 0x8F, 0, 80)[0]
    receive(machine, frame)
    assert feature(machine) == b"\x01\xff"
    invalid, _ = transmit(tx, 0x90, 0, 101)
    receive(machine, invalid)
    assert feature(machine) == b"\x01\xff"
    full, _ = transmit(tx, 0x90, 0, 72)
    receive(machine, full)
    assert feature(machine) == b"\x01\x48"
    receive(machine, bytes((21,)) + full[1:23])
    assert feature(machine) == b"\x01\xff"
    receive(machine, full)
    # Run the displaced link-loss store with its stock caller's r4 = 0.
    machine.run(0x093A, end=0x093E)
    assert machine.read(RX_PERCENT) == 0 and feature(machine) == b"\x01\xff"
    print("PASS: 200 paired percentages, stock-frame parity, diagnostic and alternate mode, truncation, HID and link loss")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="built image directory")
    parser.add_argument("original_controller", type=Path, help="base controller application (raw)")
    parser.add_argument("original_receiver", type=Path, help="base receiver application (raw)")
    args = parser.parse_args()
    verify(args.directory, args.original_controller.read_bytes(), args.original_receiver.read_bytes())
