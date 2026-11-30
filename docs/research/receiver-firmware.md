# Receiver firmware 1.00 and 1.03

Both versioned vendor containers were downloaded and matched the upstream SHA-256 pins. The receiver applications are `0x6200` bytes on 1.00 and `0xA000` on 1.03, based at `0x6000`. These are package payload extents. The upstream flasher separately documents a 1.03 app-IAP write window of `0x7000` bytes. That is evidence for the upstream workflow's target only. [Vendor pins](https://github.com/jgus-org/8bitdo-2c-re-flake/blob/main/flake.nix) · [Upstream IAP transport](https://github.com/jgus-org/8bitdo-2c-re-flake/blob/main/flasher/flash2c.py)

| Offline check | Receiver 1.00 | Receiver 1.03 |
| --- | --- | --- |
| USB paired device descriptor | `0xB538`, `2DC8:310A` | `0xF1A0`, `2DC8:310A` |
| Paired configuration descriptor | `0xB5D0`, 106 bytes | `0xF228`, 106 bytes |
| `XUSB10` compatibility string | `0xB776` | `0xF3FA` |
| 1.03 RF/USB trampoline at `0x74BE` | Precondition fails | Precondition matches |
| 1.03 shim region at `0x8350` | Contains code | Zero-filled |

Both paired configurations contain the same three interfaces. Interface 0 is vendor class `FF/5D/01`, with interrupt IN `84` and OUT `05`, 32-byte maxima and 1 ms intervals. Interface 1 multiplexes HID keyboard, mouse and consumer controls on IN `82`. Interface 2 has the vendor HID exchange on IN `83` and OUT `06`, 64 bytes. These are **high-confidence static observations**. Confirm the runtime-selected configuration with a physical capture. The idle 1.00 receiver on this PC enumerated under `301C` with HID `FFA0:0001`.

The upstream 1.03 receiver shim reads seven RF bits and puts the decoded value into the XInput stream padding, for its own Linux driver. A stock receiver may accept, ignore or interpret the modified bits differently. The 1.03 source alone cannot establish 1.00 RF or button compatibility. High confidence for the intended mapping, no local claim about its runtime behavior. [Receiver assembly](https://github.com/jgus-org/8bitdo-2c-re-flake/blob/main/patches/batt-l4r4-dongle.s) · [Upstream Linux module description](https://github.com/jgus-org/8bitdo-2c-re-flake#nixos-module)

No 1.00 receiver recovery procedure was demonstrated on this unit. Treat controller backup and restore and upstream 1.03 maintenance as separate workflows. See the [validation and recovery gates](../battery-reporting/hardware-testing.md).
