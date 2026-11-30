# Ultimate 2C battery reporting evidence

| Evidence | Finding | Confidence |
| --- | --- | --- |
| Local HID session hello | Idle receiver identified as internal PID `301C`, version 1.00. The cable-connected controller identified as internal PID `301B`, version 1.09, through external PID `310A`. The USB revision fields are separate. | High for these units |
| User's paired receiver capture | XInput returned `Wired / Full`. The receiver accepted the Ultimate 2 Wireless battery command without a reply. | Reported observation for paired mode |
| Local XInput and WGI calls | The cable-connected `310A` also returned `Wired / Full`. WGI marked it wired while returning `1000/1000 mWh` and `Discharging`. Those values do not establish a real reading for the controller. | High for the API results |
| Stock HID enumeration | None of the observed `310A` or idle `301C` collections advertised Battery Strength `0006:0020`. | High for the observed devices |
| Upstream reverse engineering | There is a candidate controller battery byte and a two-sided experimental RF transport for controller 1.09 and receiver 1.03. It puts telemetry in host input bytes consumed by a patched Linux driver. | High for patch source and matching stock anchors, limited for hardware behavior |

The controller and receiver share an external PID in the paired XInput presentation. Verify the physical connection and the session-hello reply independently. The known hello returns report `02 22`, the version in hundredths and the internal PID. The read-only probe sends one padded request beginning `81 05 00 21 01`. It leaves the general Pad8Lab update protocol outside this operation. [8BitDo Linux Software captures](https://github.com/ascendedent/8bitdo-Linux-Software#what-was-observed) · [RF patch build inputs and pinned images](https://github.com/jgus-org/8bitdo-2c-re-flake/blob/main/flake.nix)

[Battery tray observations](https://github.com/MoridaDE/8bitdo-2c-battery-tray#development-journal-protocol) corroborate live Bluetooth GATT measurements and the lack of a confirmed stock 2.4 GHz battery route. The [HaloBattery issue](https://github.com/HeyOkay/HaloBattery/issues/24) reports an apparent constant 100%. [Wireless Device Battery Monitor](https://github.com/notjiccu/wireless-device-battery-monitor) supports Xbox and Bluetooth devices generally. Those reports establish no application support for a new HID feature on `2DC8:310A`. P3 is outside the requested scope.

See [controller firmware](controller-firmware.md), [receiver firmware](receiver-firmware.md), and [Windows interoperability](windows-interoperability.md) for the evidence behind each proposed path.
