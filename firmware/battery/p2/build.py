#!/usr/bin/env python3
"""Build paired P2 bench application images. This program only accesses files."""

import argparse
from dataclasses import dataclass, replace
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import tempfile
import zlib


BASE = 0x6000
SOURCE = Path(__file__).resolve().parent
STOCK_CONTROLLER = "dfd443c77f831008aa453ee2c1c9cb6871c36f8947c548e61d4387fba0a9da70"
RING_CONTROLLER = "d7b279a425c9687716756ef7f0adf8c6131265ebfc7b8508684f5d30e7bca936"
STOCK_RECEIVER = "2ea433cdf95b42e89c5276e1f39722a47f91c10fe0eb9b199cdeaedd532bc46f"
FACTORY_RECEIVER = "f7e8bded6712cdd89969939fd79f3201952c91550ac802968a8a2ac7f66b2299"


@dataclass(frozen=True)
class Section:
    name: str
    image_address: int
    run_address: int
    stock: bytes


CONTROLLER_SECTIONS = (
    Section("radio_size_hook", 0xDD8A, 0xDD8A, bytes.fromhex("1b0b1d48")),
    Section("radio_percent_hook", 0xDDD2, 0xDDD2, bytes.fromhex("fd97e99b")),
    Section("controller_code", 0x84C0, 0x24C0, bytes(0x40)),
)
CONTROLLER_CALLS = {"radio_size_hook": "radio_size", "radio_percent_hook": "radio_percent"}
RECEIVER_SECTIONS = (
    Section("radio_receive_hook", 0x6C24, 0x0C24, bytes.fromhex("63498eab")),
    Section("disconnect_hook", 0x693A, 0x093A, bytes.fromhex("130b1c40")),
    Section("feature_hook", 0x86C4, 0x86C4, bytes.fromhex("ff979a9f")),
    Section("receiver_radio_code", 0x8258, 0x2258, bytes(0xA8)),
    Section("receiver_usb_code", 0xC0A4, 0xC0A4, bytes(0x150)),
)
RECEIVER_CALLS = {"radio_receive_hook": "radio_receive", "disconnect_hook": "disconnect", "feature_hook": "get_feature"}


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def read_at(image, address, size):
    start = address - BASE
    if start < 0 or start + size > len(image):
        raise ValueError(f"image range {address:#x}+{size:#x} lies outside the application")
    return image[start : start + size]


def load_image(path, accepted):
    image = path.read_bytes()
    if image[28 + 8 : 28 + 12] == b"KNLT":
        image = image[28:]
    if (sha256(image), len(image)) not in accepted:
        raise ValueError(f"{path.name}: unsupported application hash or length ({sha256(image)}, {len(image):#x})")
    if read_at(image, BASE + 8, 4) != b"KNLT":
        raise ValueError(f"{path.name}: missing Telink application header")
    return image


def tool(toolchain, name, *args):
    executable = toolchain / (f"tc32-elf-{name}.exe" if (toolchain / f"tc32-elf-{name}.exe").exists() else f"tc32-elf-{name}")
    return subprocess.run([str(executable), *map(str, args)], check=True, text=True, capture_output=True).stdout


def assemble(toolchain, work, target, sections):
    script = work / f"{target}.ld"
    layout = [f".{s.name} {s.run_address:#x} : {{ *(.{s.name}) }}" for s in sections]
    script.write_text("\n".join(["SECTIONS {", *layout, "}"]), encoding="ascii")
    obj, elf = (work / f"{target}.{suffix}" for suffix in ("o", "elf"))
    tool(toolchain, "as", "-o", obj, SOURCE / f"{target}.s")
    tool(toolchain, "ld", "-T", script, "-o", elf, obj)
    blobs = {}
    for section in sections:
        blob = work / f"{section.name}.bin"
        tool(toolchain, "objcopy", "-O", "binary", "-j", f".{section.name}", elf, blob)
        blobs[section.name] = blob.read_bytes()
    symbol_addresses = {}
    for line in tool(toolchain, "objdump", "-t", elf).splitlines():
        fields = line.split()
        if len(fields) >= 5 and fields[1] == "g":
            symbol_addresses[fields[-1]] = int(fields[0], 16)
    return blobs, symbol_addresses


def branch_target(address, code):
    first, second = struct.unpack("<HH", code)
    if first & 0xF800 != 0x9000 or second & 0xF800 != 0x9800:
        raise ValueError(f"invalid TC32 call at {address:#x}")
    offset = ((first & 0x7FF) << 12) | ((second & 0x7FF) << 1)
    return address + 4 + offset - 2 * (offset & 0x400000)


class Patch:
    def __init__(self, stock):
        self.image = bytearray(stock)
        self.edits = []

    def replace(self, name, address, old, new):
        if len(old) != len(new) or not old or read_at(self.image, address, len(old)) != old:
            raise ValueError(f"{name}: original bytes or size do not match at {address:#x}")
        for edit in self.edits:
            start = int(edit["address"], 16)
            if address < start + edit["length"] and start < address + len(new):
                raise ValueError(f"{name}: overlaps {edit['name']}")
        offset = address - BASE
        self.image[offset : offset + len(new)] = new
        self.edits.append({"name": name, "address": f"0x{address:X}", "length": len(new), "before": old.hex(), "after": new.hex()})

    def add_sections(self, sections, blobs, symbols, calls):
        for section in sections:
            new = blobs[section.name]
            if not new or len(new) % 2 or len(new) > len(section.stock):
                raise ValueError(f"{section.name}: invalid section size {len(new)}")
            if section.name in calls:
                symbol = calls[section.name]
                if branch_target(section.run_address, new) != symbols[symbol]:
                    raise ValueError(f"{section.name}: linked call does not reach {symbol}")
            self.replace(section.name, section.image_address, section.stock[:len(new)], new)

    def set_crc(self, target, size, stock_footer):
        # A four-byte free slot at the end of the stock payload is sufficient
        # to preserve the complete input application's CRC-32 residue.
        baseline = zlib.crc32(bytes(4))
        pivots = {}
        for bit in range(32):
            mask = 1 << bit
            value = zlib.crc32(struct.pack("<I", mask)) ^ baseline
            while value.bit_length() in pivots:
                other, basis = pivots[value.bit_length()]
                value, mask = value ^ other, mask ^ basis
            pivots[value.bit_length()] = value, mask

        delta = target ^ zlib.crc32(self.image[:size])
        adjustment = 0
        while delta:
            value, mask = pivots[delta.bit_length()]
            delta, adjustment = delta ^ value, adjustment ^ mask
        address = BASE + size - 4
        self.replace("application CRC residue", address, stock_footer,
                     struct.pack("<I", adjustment ^ int.from_bytes(stock_footer, "little")))
        if zlib.crc32(self.image[:size]) != target:
            raise ValueError("application CRC verification failed")


def add_descriptors(patch, stock, plan_path, usb_code_end):
    plan = json.loads(plan_path.read_text(encoding="utf-8-sig"))
    expected_collection = bytes.fromhex("05060901a101850109201500256475089501b142c0")
    report = read_at(stock, 0xB78C, 33) + expected_collection
    config = bytearray(read_at(stock, 0xB5D0, 106))
    config[0xB62A - 0xB5D0] = len(report)
    if (plan["stockApplicationSha256"], plan["usbInterface"], plan["batteryReportId"],
            plan["configurationReportLengthAddress"], bytes.fromhex(plan["reportDescriptorHex"]),
            bytes.fromhex(plan["configurationDescriptorHex"])) != (STOCK_RECEIVER, 2, 1, "0xB62A", report, config):
        raise ValueError("descriptor plan does not match the verified paired receiver configuration")
    report_address = (usb_code_end + 3) & ~3
    application_end = ((report_address + len(report) + 3) & ~3) + 4
    if application_end > BASE + len(stock):
        raise ValueError("USB code and report descriptor do not fit in receiver application")
    fill = b"\xff" if sha256(stock) == FACTORY_RECEIVER else b"\x00"
    patch.replace("paired HID report descriptor", report_address, fill * len(report), report)
    patch.replace("paired configuration HID report length", 0xB62A, b"\x21\x00", struct.pack("<H", len(report)))
    patch.replace("interface 2 HID report length", 0xA748, b"\x21\xa3", bytes((len(report), 0xA3)))
    patch.replace("interface 2 HID report address", 0xA784, struct.pack("<I", 0xB78C), struct.pack("<I", report_address))
    patch.replace("Telink declared application size", 0x6018, struct.pack("<I", 0x60A4), struct.pack("<I", application_end - BASE))
    patch.set_crc(0xFFFFFFFF, application_end - BASE, fill * 4)
    return application_end - BASE


def build(controller, receiver, descriptor_plan, toolchain, output):
    controller = load_image(controller, {(STOCK_CONTROLLER, 0x12400), (RING_CONTROLLER, 0x13000)})
    receiver = load_image(receiver, {(STOCK_RECEIVER, 0x6200), (FACTORY_RECEIVER, 0x6200)})
    receiver_sections = RECEIVER_SECTIONS
    if sha256(receiver) == FACTORY_RECEIVER:
        receiver_sections = tuple(replace(section, stock=b"\xff" * len(section.stock))
                                  if section.name == "receiver_usb_code" else section for section in receiver_sections)
    with tempfile.TemporaryDirectory() as scratch:
        work = Path(scratch)
        tx_blobs, tx_symbols = assemble(toolchain, work, "controller109", CONTROLLER_SECTIONS)
        rx_blobs, rx_symbols = assemble(toolchain, work, "receiver100", receiver_sections)
    tx, rx = Patch(controller), Patch(receiver)
    tx.add_sections(CONTROLLER_SECTIONS, tx_blobs, tx_symbols, CONTROLLER_CALLS)
    rx.add_sections(receiver_sections, rx_blobs, rx_symbols, RECEIVER_CALLS)
    receiver_size = add_descriptors(rx, receiver, descriptor_plan, 0xC0A4 + len(rx_blobs["receiver_usb_code"]))
    tx.set_crc(zlib.crc32(controller[:0x12400]), 0x12400, bytes(4))
    if zlib.crc32(tx.image) != zlib.crc32(controller):
        raise ValueError("controller full image CRC verification failed")
    output.mkdir(parents=True, exist_ok=False)
    manifest = {"status": "Offline bench candidates. Hardware operation and receiver recovery are unverified.",
                "applicationBase": f"0x{BASE:X}", "images": {}}
    for name, stock, patch, symbols in (("controller-1.09", controller, tx, tx_symbols), ("receiver-1.00", receiver, rx, rx_symbols)):
        residue = zlib.crc32(patch.image)
        filename = f"{name}-p2.app.bin"
        (output / filename).write_bytes(patch.image)
        manifest["images"][name] = {"filename": filename, "inputSha256": sha256(stock), "sha256": sha256(patch.image),
                                     "size": len(stock), "crc32": f"0x{residue:08X}", "edits": patch.edits,
                                     "symbols": {name: f"0x{value:X}" for name, value in symbols.items()}}
    manifest["images"]["receiver-1.00"]["declaredSize"] = receiver_size
    manifest["images"]["receiver-1.00"]["declaredCrc32"] = "0xFFFFFFFF"
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--controller", type=Path, required=True)
    parser.add_argument("--receiver", type=Path, required=True)
    parser.add_argument("--descriptors", type=Path, required=True, help="paired receiver-p2-descriptors JSON")
    parser.add_argument("--toolchain", type=Path, required=True, help="directory containing TC32 binutils")
    parser.add_argument("--out", type=Path, required=True, help="new output directory")
    args = parser.parse_args()
    try:
        build(args.controller, args.receiver, args.descriptors, args.toolchain.resolve(), args.out)
    except (ValueError, OSError, KeyError, subprocess.CalledProcessError) as error:
        parser.exit(1, (getattr(error, "stderr", None) or str(error)) + "\n")


if __name__ == "__main__":
    main()
