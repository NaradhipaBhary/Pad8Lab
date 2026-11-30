# Battery diagnostics and hardware validation

## Read-only diagnostics

Run from the repository root on Windows with .NET 10.

```powershell
dotnet run --project tests/HardwareCheck -- devices
dotnet run --project tests/HardwareCheck -- receiver-info --json
dotnet run --project tests/HardwareCheck -- battery-capabilities --json
dotnet run --project tests/HardwareCheck -- battery --json
dotnet run --project tests/HardwareCheck -- battery-watch --interval 5 --count 12 --csv
```

`battery-watch` runs until Ctrl+C when `--count` is omitted. `--json` writes one JSON object per sample. XInput reports slots, WGI reports gamepads, and HID reports individual collections. Avoid joining them by index or assuming a wired `310A` observation is from the receiver. A present HID collection with a declared null returns `unknown` because the standard does not distinguish expiration and link loss on the wire. The native readings and receiver identity status do not estimate elapsed battery life.

`receiver-info` uses Pad8Lab's device lock and sends the normal-mode session hello. The other battery probes use Windows read APIs. The legacy probe below is optional and uses the inbox v0 ABI of the Windows SDK. Run it from an x64 Visual Studio Developer Command Prompt configured for Windows SDK 10.0.26100.0.

```cmd
mkdir tests\HardwareCheck\obj\battery-check
cl /nologo /std:c++17 /W4 /WX /EHsc /MT /Fo:tests\HardwareCheck\obj\battery-check\GameInputV0.obj /Fe:tests\HardwareCheck\obj\battery-check\GameInputV0.exe tests\HardwareCheck\GameInputV0.cpp
tests\HardwareCheck\obj\battery-check\GameInputV0.exe
```

Use the pinned vendor URLs in the [upstream flake](https://github.com/jgus-org/8bitdo-2c-re-flake/blob/main/flake.nix) to acquire the exact 1.00 and 1.03 receiver containers and the 1.09 controller container. Keep these files private and outside version control. `firmware-analyze` checks the entire file SHA-256, reports the recognized application hash, and checks stock signatures, open-source patch preconditions and overlap. A match identifies a reference image. It does not establish eligibility to flash.

```powershell
dotnet run --project tests/HardwareCheck -- firmware-analyze receiver-1.00.dat
dotnet run --project tests/HardwareCheck -- firmware-analyze controller-1.09.dat
# After the analyzer recognizes the controller container, extract the payload for parity.
$bytes = [IO.File]::ReadAllBytes((Resolve-Path 'controller-1.09.dat').Path)
[IO.File]::WriteAllBytes((Join-Path (Get-Location) 'controller-1.09.app.bin'), [byte[]]$bytes[28..($bytes.Length - 1)])
dotnet run --project tests/ParityCheck -- --stock-app controller-1.09.app.bin
dotnet test tests/Pad8Lab.Core.Tests
```

To rerun the independent firmware-source test with a C99 compiler such as GCC:

```powershell
$testDir = New-Item -ItemType Directory -Force tests/HardwareCheck/obj/battery-check
$binary = Join-Path $testDir.FullName BatteryHidTest.exe
gcc -std=c99 -Wall -Wextra -Werror -pedantic firmware/battery/battery_hid.c tests/HardwareCheck/BatteryHidTest.c -o $binary
& $binary
```

## Rumble discharge check

Connect the controller through the patched receiver and leave the controller's USB cable unplugged. With one XInput controller connected, run these in separate PowerShell windows.

```powershell
dotnet run --project tests/HardwareCheck -- battery-watch --interval 15 --csv
dotnet run --project tests/HardwareCheck -- rumble-discharge
```

The discharge command uses 60% left and 45% right rumble for up to ten minutes. It stops on two successive wireless readings below 100%, a connection change, or Ctrl+C. If the first reading is already below 100%, it exits before activating the motors. Check the Battery Strength reading again with the motors stopped.

## Captures and acceptance

1. Connect only the original receiver and pair the controller without a data cable attached. Capture the receiver while idle, then while paired, using USBView and `pnputil /enum-devices /connected /deviceids /services /relations`. Run the probes above in both states. Keep the raw XInput type and level, WGI capacities, HID collection paths and internal firmware IDs. Redact device instance IDs from shared logs.
2. Record enumeration and traffic for a genuine Xbox 360 wireless receiver with a rechargeable reference controller. Use USBPcap with Wireshark on the relevant USB bus. Capture descriptors, connection and slot changes, status refresh, input, rumble and departure. Correlate endpoint payloads with XInput and WGI output. Repeat with a genuine wired controller to distinguish the two transports. Take a separate Game Bar observation for each applicable case. [Microsoft USBView](https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/usbview) · [USBPcap](https://desowin.org/usbpcap/)
3. For RF validation, collect the stock controller 1.09 battery value from BLE service `180F`, characteristic `2A19` at several stable charge states. Match these observations to receive-side RF frames or a passive RF trace for the same unit on 2.4 GHz. One charging/cable transition is useful for distinguishing battery, external power and charge flags. Retain firmware SHA-256, direction, relative time, connection and charge state. Keep pairing and unit-specific data private. Use the trace to confirm where the receiver can get the battery value and which packet changes are safe.
4. Before installing any candidate, verify TC32 branch and calling conventions, original-byte requirements, whole-image hash, write bounds, checksum behavior and composition with existing tweaks. For P2, capture the physical HID interface's report descriptor and Feature reads. Verify driver binding and interface ownership for both XUSB and HID.

| Scenario | Required hardware observation |
| --- | --- |
| Full, partial and low charge | Stable changes agree with stock BLE within the resolution of each interface. Validate all four XInput levels independently. |
| Charging | Report the charging state wherever the transport supports it. Use the stock indication as a reference. |
| Link loss and reconnect | No stale reading after loss. No reading for a new link until fresh telemetry arrives. |
| Receiver replug, Windows restart, suspend/resume | Input, rumble and reporting resume with the inbox Windows stack. |
| Game Bar and third-party HID client | Verify each application's display. Confirm it follows the correct device and charge changes. |
| Continuous input and full rumble | Compare report rate, latency and connection stability against stock. Exercise sticks, triggers, D-pad and every extra button. Measure battery overhead against stock. |
| Wired and Bluetooth modes | Confirm their existing control, pairing, charging and battery behavior. |
| Multiple controllers | Verify each reading is associated with its own controller after reordering, reconnect and device removal. |
| Recovery | Verify same-unit stock restoration and recovery of pairing, input and rumble for each modified unit. |

## Backup and recovery

Pad8Lab already supports the controller's two-pass, same-unit flash backup and restore checks. Use the original unit's backup and preserve its hash before any future controller experiment. A vendor update container or raw application payload contains only vendor application data. Keep the original full backup for recovery and follow the existing [controller safeguards](../../SAFEGUARDS.md).

The receiver 1.00 unit has no validated recovery routine in Pad8Lab. Before any receiver write, independently verify its read protocol, active application boundaries, same-unit backup and a known recovery route outside the application being changed. Keep bootloader, pairing, address and calibration storage outside every write plan. A coordinated upgrade also needs a compatible midpoint and a rollback order that leaves the receiver and controller usable if the second operation fails. Physical writes require explicit authorization.
