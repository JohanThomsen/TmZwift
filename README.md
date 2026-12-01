# ZwiftKit

Simulated **Wahoo Kickr Core + Zwift Cog (virtual shifting) + Zwift Play controllers** for building
and testing an app without the hardware. It's built so you can swap in real Bluetooth devices later.

```
src/ZwiftKit              what your app uses: interfaces, RideSession, BLE protocol codecs
src/ZwiftKit.Simulation   simulated devices (physics + clock) that implement those interfaces
demo/ZwiftKit.Demo        interactive console sim + scripted NDJSON output
tests/ZwiftKit.Tests      protocol, shifting and physics tests
```

## Run

```powershell
dotnet run --project demo/ZwiftKit.Demo                  # interactive, real time (keys listed on screen)
dotnet run --project demo/ZwiftKit.Demo -- --script      # 2-minute scripted ride as NDJSON on stdout
dotnet run --project demo/ZwiftKit.Demo -- --script --raw  # ...plus every raw BLE notification as hex
dotnet run --project demo/ZwiftKit.Demo -- --encrypted     # Zwift Play with ECDH + AES-CCM, like the Zwift app
dotnet run --project demo/ZwiftKit.Demo -- --ftms          # ERG/SIM over FTMS instead of the Zwift trainer protocol
dotnet test
```

Interactive keys: `←`/`→` shift easier/harder (left/right shift buttons), `WASD` left D-pad, `I J K L` = Y Z B A,
`Z`/`X` paddle tilt, `C`/`V` paddle squeeze (brake), `Q`/`O` On buttons, `↑`/`↓` grade, `E` toggle ERG,
`[`/`]` ERG watts, `+`/`-` rider effort, `R` hold cadence vs. hold power, `P` pedal/coast.

## Xbox controller (XInput) mapping app

```powershell
dotnet run --project app/ZwiftKit.GamepadApp
```

A virtual Xbox 360 controller that games see as a normal XInput pad:

| Input | Output |
|---|---|
| Power at or above (ERG target − tolerance) | **R2** at 100 % (otherwise 0 %) |
| Zwift Play paddles (left / right) | **Left stick X** (left / right) |
| Zwift Play **A** | Xbox **A** (more buttons can be mapped in the table) |
| Shift buttons | still change virtual gears on the trainer |

- The app puts the trainer in **ERG mode**. Target = *ERG target on flat* + *W per % grade* × current grade, and
  it's re-sent whenever the grade changes. R2 is held while power is no more than *tolerance* (default 10 %) below the
  target, which covers ERG jitter. Going above the target never releases R2. If the rider can't hold the target or
  stops pedaling, R2 releases.
- The grade is set in `GamepadMapper.GradePercent` (by hand in the app for now; it can come from the game later).
  For other target rules, implement `IErgTargetPolicy` and set `GamepadMapper.TargetPolicy`.
- Turning the ERG mapping off returns the trainer to SIM mode at the current grade.
- Settings are saved to `%APPDATA%\ZwiftKit\gamepad-mapping.json`.
- Needs the **ViGEmBus** driver (https://github.com/nefarius/ViGEmBus/releases) to create the virtual controller.
  Without it, the app runs in preview mode and shows what it would send.
- The mapping logic (`ZwiftKit.Gamepad`) has no Windows dependency and works with any `RideSession`, simulated or real.

## Trackmania plugin

`plugin/` is an Openplanet plugin that sends the road grade under your car to the app, so climbs in game raise the
ERG target. See `plugin/README.md` for install steps (needs Openplanet's Developer signature mode).

## Using it in your app

```csharp
var world = new SimulatedWorld();
ITrainer trainer = world.Trainer;             // later: your BLE Kickr Core implementation
IPlayControllers controllers = world.Controllers; // later: your BLE Zwift Play implementation

using var session = new RideSession(trainer, controllers);
session.TrainerData  += (_, s) => ...;  // speed, cadence, power at ~4 Hz
session.GearChanged  += (_, g) => ...;  // virtual gear 1..24 + ratio
session.ButtonChanged += (_, b) => ...; // every Zwift Play button press/release
await session.StartAsync();

world.Rider.TargetCadenceRpm = 95;                         // act as the rider
world.Controllers.Click(PlaySide.Right, PlayButton.Shift); // shift harder
world.Advance(1.0);                                        // simulated time only moves when you advance it
```

Your app code should only touch `RideSession`, `ITrainer` and `IPlayControllers`. `SimulatedWorld` is only
used to set things up and to act as the rider.

## Replacing the simulator with real hardware

The simulated devices speak the real byte formats end to end, and the app side of every exchange uses
the same classes a Bluetooth implementation would. A BLE implementation (e.g. a new `ZwiftKit.Ble` project using
`Windows.Devices.Bluetooth`) only has to move bytes:

1. **Trainer (`ITrainer`)**, Zwift trainer protocol (unencrypted), service `BleUuids.ZwiftService`:
   - subscribe `ZwiftSyncTx` (indicate) and `ZwiftAsyncNotify` (notify), write `ZwiftHubProtocol.RideOn` to `ZwiftSyncRx`
   - ERG / SIM / gear: write `ZwiftHubProtocol.EncodeCommand(...)` / `EncodeGearRatio(ratio)` to `ZwiftSyncRx`
   - data: `ZwiftHubProtocol.TryDecodeRidingData` on each `ZwiftAsyncNotify` notification → raise `DataReceived`
   - (alternative for ERG/SIM: FTMS via the `Ftms` codecs; the gear ratio still needs the Zwift protocol)
2. **Zwift Play (`IPlayControllers`)**: per controller, create a `ZwiftPlayConnection(tracker, encrypted)`,
   write `CreateHandshake()` to `ZwiftSyncRx`, pass `ZwiftSyncTx` indications to `OnSyncTx` and `ZwiftAsyncNotify`
   notifications to `OnAsync`. Raise the `PlayStatusTracker`'s events. Try `encrypted: false` first (what
   BikeControl does); use `true` if the controller won't talk plaintext.

## Protocol sources and confidence

| What | Source | Confidence |
|---|---|---|
| Trainer `0x03` riding data, `0x04` commands (gear ratio ×10000) | [Makinolo: Zwift trainer protocol](https://www.makinolo.com/blog/2024/10/20/zwift-trainer-protocol/), [zwift-ride-shifter-controller](https://github.com/richenip/zwift-ride-shifter-controller) (tested on a Kickr Core with Cog) | High; tests decode Makinolo's example bytes exactly |
| Play keypad fields 1–9, 0 = pressed, zigzag tilt/brake | [Makinolo: Zwift Play](https://www.makinolo.com/blog/2023/10/08/connecting-to-zwift-play-controllers/) | High |
| Play encryption (P-256, HKDF-SHA256 36 B, AES-256-CCM 4 B tag, nonce = prefix‖counter) | Makinolo, [ajchellew/zwiftplay](https://github.com/ajchellew/zwiftplay) (reported working) | Medium. The HKDF `info` and whether salt keys carry the `04` prefix are unconfirmed; both are settings in `ZwiftPlayCryptoOptions` |
| Plain `RideOn` (no encryption) for Play | [BikeControl](https://github.com/OpenBikeControl/bikecontrol) | Works on older firmware; newer firmware may need unlocking in the Zwift app |
| 24-gear ratio table | community code, no official source | Medium |

## Caveats

- Handshake reply headers vary between sources (`01 01`, `00 09`, `01 03`, `01 04`); the parser accepts any.
- Trainer riding-data fields 5 and 6 are decoded but their meaning is unknown. Play battery (`0x19`) isn't parsed.
- Zwift sends CWa 0.51 to the trainer. The simulator treats CWa like FTMS's wind coefficient and defaults to
  0.20 so virtual speeds look realistic.
- The P-256 key exchange is implemented by hand because .NET 7 can't return the raw ECDH secret. Moving to .NET 8
  would let you use `ECDiffieHellman.DeriveRawSecretAgreement` instead. It isn't constant-time.
- The physics model is simplified: realistic enough for app testing, but not a Zwift speed model.
