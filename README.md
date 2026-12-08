# 8BitDo Ultimate 3 extra buttons as keyboard keys

The 8BitDo Ultimate 3 for Xbox has four back buttons (L4, R4, PL and PR), plus
Square, Star and Share. On Windows, using the 2.4G dongle, none of them are
visible to games. The 8BitDo software can only map them to the standard Xbox
buttons. I use the dongle because it's the only mode where the headset jack
works, so Bluetooth (where the back buttons are just HID buttons) wasn't an
option.

`backkeys/` is a DLL that Special K loads into a game. It reads these buttons
anyway and presses keyboard keys for them. I use it in The Last of Us Part I.

The write-up, with a prebuilt DLL:
[rhtenhove.nl](https://rhtenhove.nl/2026/12/8bitdo-back-buttons-on-the-dongle/).

## How it works

On the dongle the controller is an Xbox One (GIP) controller, `2DC8:2072`, on
Microsoft's driver. XInput, Windows.Gaming.Input (paddles included),
RawGameController and GameInput only report the standard buttons. Pressing L4
does send an input report, but with nothing set in it.

The 8BitDo app's button test switches the controller to a test mode that sends
an extra report with every button. It uses GIP vendor messages, `0x13` from the
PC and `0x12` back, with a 60 byte payload:

| Direction | Message | Payload | What it does |
|---|---|---|---|
| PC → pad | `0x13` | `04 07 00 00` | sent first, resets |
| PC → pad | `0x13` | `04 07 00 01` | enables test mode |
| PC → pad | `0x13` | `04 55` | heartbeat every 400 ms, without it test mode stops |
| pad → PC | `0x12` | `04 00 03 00 0c …` | test report, sent when something changes |
| PC → pad | `0x13` | `04 02 …` | reads the stored config, in 41 byte chunks (832 bytes) |
| PC → pad | `0x13` | `04 60 00 03` | motion calibration, answered with `04 00 60` |

In the test report, with the leading `04` as byte 0:

| Button | Bit | Default key |
|---|---|---|
| L4 | byte 18, `0x20` | F8 |
| R4 | byte 19, `0x40` | F9 |
| PL | byte 19, `0x02` | F10 |
| PR | byte 19, `0x04` | F11 |
| Square | byte 19, `0x08` | F5 |
| Star | byte 18, `0x01` | F6 |
| Share | byte 19, `0x20` | F7 |

The other buttons are in byte 17, the sticks in bytes 20 to 23. Byte 7 bit
`0x20` toggles by itself. Normal input keeps working while test mode is on.
[`capture/vendor-messages.txt`](capture/vendor-messages.txt) has the messages
as captured from the app.

To send and receive these messages on Windows you register a factory with
`Windows.Gaming.Input.Custom.GameControllerFactoryManager.RegisterCustomFactoryForGipInterface`
for the gamepad interface `{082E402C-07DF-45E1-A5AB-A3127AF197B5}`, and use
`GipGameControllerProvider.SendMessage`. The object you return from
`CreateGameController` also has to implement an undocumented interface,
`{06e58977-7684-4dc5-bad1-cda52a4aa06d}`. It's IInspectable plus
`HRESULT SetOuter(IInspectable*)`, and I called it `IAggregableInspectable`. I
found it by disassembling the 8BitDo app's `D4XGaming.Devices.dll`. Without it
the controller never reaches your factory's object.

Windows only delivers controller input to the app in the foreground, and the
8BitDo test screen has the same limitation. So this has to run inside the game,
which is why it's a DLL. Things that didn't work: `\\.\XboxGIP` doesn't exist
on my Windows build, the driver's interface
`{020bc73c-0dca-4ee3-96d5-ab006ada5938}` only takes IOCTLs, and GameInput's
background mode doesn't include the vendor report.

Test mode also makes the controller report raw stick positions, also in the
normal input the game reads, so the deadzone and anti-deadzone from the 8BitDo
profile no longer apply. The DLL does them itself, from `LEFT_DEADZONE`,
`LEFT_ANTI_DEADZONE`, `RIGHT_DEADZONE` and `RIGHT_ANTI_DEADZONE` in its ini (in
percent). It replaces the game exe's `XInputGetState` import (and
`XInputGetStateEx`) with a wrapper. Games that load XInput differently don't
get this, which the log mentions.

There's no gyro data on the dongle. The test report doesn't have it, and motion
calibration is a single command after which the controller calibrates by
itself. I captured that with the controller still and while moving it, and no
sensor data came through. In Bluetooth mode (`2DC8:202F`) the controller does
send raw gyro data, and the back buttons are normal HID buttons there (L4 =
byte 10 `0x01`, R4 = byte 10 `0x02`, PR = byte 8 `0x04`, PL = byte 8 `0x20`).

## Install

Only use this in offline games. Injecting a DLL into a game with anti-cheat can
get you banned.

```powershell
cd backkeys
.\build.ps1
$d = "$env:LOCALAPPDATA\Programs\Special K\PlugIns\ThirdParty\8BitDo"
New-Item -ItemType Directory -Force $d | Out-Null
Copy-Item target\release\bitdo_backkeys.dll $d    # with the game closed
Copy-Item bitdo_backkeys.example.ini "$d\bitdo_backkeys.ini"
```

Then add this to the game's Special K profile,
`%LOCALAPPDATA%\Programs\Special K\Profiles\<game>\SpecialK.ini`. That file is
UTF-16, and Special K rewrites it, so edit it with the game closed:

```ini
[Import.BitdoBackKeys]
Architecture=x64
Role=ThirdParty
When=PlugIn
Filename=C:\Users\<you>\AppData\Local\Programs\Special K\PlugIns\ThirdParty\8BitDo\bitdo_backkeys.dll
```

`bitdo_backkeys.ini` sets the key for each button, and is read again whenever
the game gets focus. Keys are sent as virtual key plus scancode. The Last of Us
ignored F13 to F16, and numpad keys worked but showed up as digits, so I use F5
to F11. Some games switch their button prompts to keyboard icons when you press
one.

Special K's own screenshot hotkeys are F8 and F9 by default, so L4 and R4 also
took screenshots. I unbound them (`InsertOSD=<Not Bound>` and
`WithoutOSD=<Not Bound>` under `[Screenshot.System]` in
`%LOCALAPPDATA%\Programs\Special K\Global\osd.ini`, edited with all Special K
games closed).

`bitdo_backkeys.log` next to the DLL shows what happens: the factory being
registered, the controller being found, test mode being enabled, and each key.

## What's in here

```
backkeys/         the DLL (Rust)
  build.ps1       release build
  tester/         small WinForms app that loads the DLL and shows the keys
padprobe/         the C# tool I used to figure this out: XInput, WGI,
                  RawGameController, GameInput, HID and the GIP messages side
                  by side, with a test mode toggle
  gipraw/         tried reading \\.\XboxGIP directly
  re/scripts/     pefile/capstone scripts for vtables, imports and disassembly
capture/
  vendor-messages.txt   the vendor messages from the app's button test and
                        motion calibration
```
