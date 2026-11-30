# 2.4 GHz battery reporting status

| Priority | Delivered | Remaining gate |
| --- | --- | --- |
| P0 · XInput and XUSB | Native API probe, filtering of `Wired / Full`, stock descriptor and inbox driver analysis | The wired `XUSB10` presentation has no verified native battery route. An alternate presentation needs driver matching and a genuine wireless reference capture. No P0 firmware patch is available. |
| P1 · Windows Gaming Input and GameInput | WGI capacity and status probe, wired capacity verification rule for `2DC8:310A`, and a separately compiled GameInput v0 probe | A firmware path to a meaningful WGI battery report and Xbox Game Bar still needs verification. Current GameInput has no battery-state API. |
| P2 · Standard USB HID | Controller 1.09 and receiver 1.00 patches passed offline execution tests and were installed and read back on the bench pair. Windows read 100% and then 99% from HID Battery Strength through the paired receiver with the controller cable unplugged. The reading stayed at 99% after stopping rumble. | Validate other charge levels, live link loss and reconnect, gameplay regressions, and interrupted-write recovery. |
| P4 · Development diagnostics | HardwareCheck commands `battery`, `battery-watch`, `battery-capabilities`, `receiver-info`, `firmware-analyze` and `rumble-discharge`, including the live paired HID read. | The legacy GameInput probe is built separately. Diagnostic association is per API. |

The portable [receiver report code](../../firmware/battery/battery_hid.c) is a firmware source module for eventual integration. It expects validated battery samples from the current RF link. Disconnect and reconnect invalidate the previous sample immediately. A valid sample expires after 120 seconds, a provisional window for the brief's proposed 30–60 second update interval. Zero remains a valid measurement. A disconnected, expired or invalid sample produces the HID null value. The module defines no RF packets, XInput charge thresholds, or charging and protection controls.

The upstream 1.03 receiver shim preconditions fail on 1.00, and its companion controller shim overlaps the Bluetooth Xbox report map. The P2 candidate uses separate version-pinned code locations and the native diagnostic packet layout. The offline tool emits application files only.

Verification included the solution build, Core tests, native C HID tests, the vendor-controller-image parity check and a live diagnostic baseline with the stock receiver. The [research findings](../research/battery-reporting.md) describe that baseline.

See the [receiver 1.00 bench notes](receiver-1.00-p2.md) for the paired capture, radio path, USB command comparison and offline build. The [hardware test and recovery procedure](hardware-testing.md) covers acceptance.
