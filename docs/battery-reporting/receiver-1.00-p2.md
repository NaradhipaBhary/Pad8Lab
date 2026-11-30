# Receiver 1.00 P2 bench notes

## Paired USB observations

The receiver started as `2DC8:301C` with one vendor HID collection. After the controller connected in 2.4 GHz mode with its cable disconnected, the receiver presented as `2DC8:310A`. Its session-hello reply still identified internal PID `301C` and firmware 1.00. Windows loaded `xusb22` for interface zero through compatible ID `USB\MS_COMP_XUSB10`. XInput returned wired/full and WGI marked the gamepad wired. The five HID collections exposed no Battery Strength usage and had no Feature reports.

The physical USB device descriptor (18 bytes) and configuration (106 bytes) matched the hash-verified 1.00 application byte for byte at `0xB538` and `0xB5D0`. The live read used the Windows USB hub descriptor API. The separate Windows UCX event trace contained transfer events. It provided no evidence about battery values on the proprietary radio link.

## Receiver 1.00 firmware anchors

| Address | Observed behavior in the stock 1.00 application |
| --- | --- |
| `0xA6C0` | Selects the USB configuration. In paired XInput mode it returns 106 bytes at `0xB5D0`. |
| `0xA728` | Selects the HID report descriptor. For paired interface 2 it returns 33 bytes at `0xB78C`, using the length instruction at `0xA748` and pointer at `0xA784`. |
| `0x6B24` → `0x6C24` → `0x6C34` | Validates a received packet, copies 18 application bytes, verifies their additive checksum, and handles the `0x8E` status fields. DMA buffer byte 24 is copied to `0x842E1C`. |
| `0x8648` → `0x86C4` → `0x85FC` | Handles device-to-host HID class requests. The stock `bRequest=1` branch returns without filling a battery response. The P2 handler scopes the new response to interface 2, Feature report ID 1, and uses the stock endpoint-zero FIFO routine at `0x8418`. |
| `0x75C0` → `0x7632` → `0x71C4` | Reads the processed input buffer at RAM `0x842FF0` and passes it into the XInput packer. The candidate leaves this path and its descriptors alone. |
| `0xA61C` | Receiver-local output report dispatcher. It checks for `81 05` before dispatching its own handlers. The observed identification reply demonstrates that the paired vendor USB interface terminates on the receiver. |

These are image addresses. Reproduce the disassembly with a TC32-enabled `objdump` using the exact stock payload and arguments `-D -b binary -m tc32 -M force-thumb --adjust-vma=0x6000`. The Windows binutils used here came from the pinned TC32 workbench. [TC32 workbench and toolchain](https://github.com/rgov/Ghidra_TELink_TC32/tree/2ca17ac74147f3cf5273b4673a5eef2aaf993594) · [Upstream RF patch](https://github.com/jgus-org/8bitdo-2c-re-flake/blob/main/patches/battery-ctrl.s)

## USB command reuse

The cable-connected Ultimate 2C Wireless and its paired receiver both expose the same vendor report IDs. Their replies distinguish the controller from the receiver. Stock receiver 1.00 handles identification locally, and upstream controller disassembly traces the stock report-`81` handler from USB rather than radio. The cable battery request `81 05 00 5B` is an extension implemented by the macOS toolkit's patched controller firmware. Its USB packet format can be reused in a receiver implementation after the receiver has a source of actual battery samples. A raw request copied into an application cannot create that source. [Stock captures and disassembly](https://github.com/ascendedent/8bitdo-Linux-Software#what-the-firmware-says) · [Patched cable battery command](https://github.com/arithon-f/8bitdo-ultimate-2c-toolkit/blob/main/docs/firmware-notes.md)

## Stock radio telemetry

The stock controller already has a battery-bearing diagnostic frame. In the frame builder at `0x6CA0`, the diagnostic flag at `0x843468` selects `0x8E`. The send routine at `0xDD78` uses a 22-byte RF payload under that flag and calls the stock battery estimator `0xB5A8` at `0xDDD2`. It writes the percentage to DMA buffer byte 24, which is RF payload byte 19 when counting from zero. The equivalent ordinary frame has a 20-byte RF payload. Receiver 1.00 copies the extra status for `0x8E`, and the proprietary diagnostic report `02 66` includes the same battery byte at report offset 22. The paired XInput path continues to use the stock input packer. The extended packet and its percentage are supported by both firmware images' instruction paths. They have not been observed in a live RF capture. [Controller evidence](../research/controller-firmware.md)

Both patches are needed for P2 during ordinary paired XInput play. The controller reuses the diagnostic frame's length and two status locations for `0x90` and `0x8D` while retaining their original type, first 18 payload bytes and input checksum. It reads the cached percentage at `0x843415`, which the stock ADC conversion path writes at `0xB6CE` and which the installed cable battery feature reads. The estimator is still called at its existing site for diagnostic traffic. The stock 1.09 estimator produces 1–100, so the receiver treats boot or cleared cache value 0 and out-of-range values as HID null (`FF`). The receiver checks the packet type and length after stock integrity validation. A later accepted legacy frame or the stock link-loss path clears the previous sample. The DInput RF frame `0x8F` keeps its ordinary length. USB battery reporting is scoped to the paired XInput configuration.

## Descriptor fragments

The offline builder checks the exact stock 1.00 image SHA-256 and requires the paired device and configuration descriptors to match the image. It appends the 21-byte Battery Strength collection to interface 2's 33-byte stock report descriptor. The only difference in the 106-byte USB configuration fragment is the report descriptor length at `0xB62A`, from 33 to 54. Report ID 1 is unused in the stock interface 2 report descriptor. Interface zero and the other existing interfaces retain their descriptors and endpoints.

From an x64 Visual Studio Developer Command Prompt, build the read-only USB descriptor reader. Run from the repository root with the controller connected through its receiver.

```cmd
mkdir tests\HardwareCheck\obj\battery-check
cl /nologo /std:c++17 /W4 /WX /EHsc /MT /Fo:tests\HardwareCheck\obj\battery-check\ReceiverUsbDescriptors.obj /Fe:tests\HardwareCheck\obj\battery-check\ReceiverUsbDescriptors.exe tests\HardwareCheck\ReceiverUsbDescriptors.cpp cfgmgr32.lib
tests\HardwareCheck\obj\battery-check\ReceiverUsbDescriptors.exe > tests\HardwareCheck\obj\battery-check\paired-descriptors.txt
dotnet run --project tests/HardwareCheck -- receiver-p2-descriptors receiver-1.00.dat tests\HardwareCheck\obj\battery-check\paired-descriptors.txt
```

The descriptor command emits JSON for offline review. To build the paired application images, run the version-pinned builder with TC32 binutils (`as`, `ld`, `objcopy`, `objdump`). Use either the exact stock controller 1.09 image or the exact padded 1.09 ring-normal image built with toolkit v1.2.0. The latter retains the installed cable battery extension.

```powershell
python -B firmware/battery/p2/build.py --controller controller-1.09.app.bin --receiver receiver-1.00.bin --descriptors p2-descriptors.json --toolchain path/to/tc32-binutils --out tests/HardwareCheck/obj/p2-build
python -B firmware/battery/p2/verify.py tests/HardwareCheck/obj/p2-build controller-1.09.app.bin receiver-1.00.bin
```

The builder checks the entire input hash and each edited byte range. The controller code at image `0x84C0` runs at RAM address `0x24C0`. The receiver RF hooks and code at `0x693A`, `0x6C24` and `0x8258` likewise run at addresses `0x6000` below their image addresses. The receiving USB shim and moved interface 2 descriptor are in the application tail. The receiver found on the bench matched the vendor body through `0xC09F` and differed in the original footer and erased tail. The builder accepts that exact factory payload, preserves its original footer bytes, and emits a new CRC-32 footer at the end of the extended declared receiver image. The receive and control hooks do not allocate persistent RAM. The output directory holds the two raw application files and a manifest of hashes, addresses and byte edits. [Telink startup header](https://github.com/telink-semi/tc_ble_simple_sdk/blob/master/b80_ble_sdk/boot/cstartup_flash.S) · [Telink linker layout](https://github.com/telink-semi/tc_ble_simple_sdk/blob/master/b80_ble_sdk/project/tlsr_tc32/B80/boot.link)

Offline verification runs the assembled TC32 paths with modeled RF transmission, DMA input, and USB FIFO I/O. It covers both controller base images, all 100 supported gauge values on both extended frame types, legacy input parity, diagnostic and alternate mode behavior, length checks, HID request routing and disconnect.

## Paired hardware result

On December 1, 2026, the receiver and controller were each backed up in two matching full reads. The receiver also entered its stock bootloader, returned a full read identical to the backup, and restarted into idle before any write. The installed patches were verified by application read-back for both devices. The receiver's full post-write read matched the planned flash image, including the original contents outside its application write range. After restarting it responded over USB and its application read-back still matched.

The controller reported 100% through its direct USB battery command before the cable was removed. With the controller then connected over 2.4 GHz, Windows identified the sole device as receiver 1.00 with internal PID `0x301C` and exposed the new HID collection on interface 2. Three successive Feature report `0x01` reads returned raw `100` in the declared 0–100 range. A continuous rumble test brought the reported level down to 99%. The test stopped after two consecutive below-full readings, and three further reads with the motors stopped stayed at 99%. Other battery levels, live disconnect behavior, and recovery from an interrupted write remain untested on hardware.
