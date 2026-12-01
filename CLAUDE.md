# ZwiftKit: project handoff notes

This is the context file for continuing the project, possibly on another PC. Read it first. The user-facing docs
are in `README.md`, including how to run things and a table of protocol sources.

## Goal

A C# app that reads a **Wahoo Kickr Core with Zwift Cog** (virtual shifting) and **Zwift Play controllers**
and turns them into a **virtual Xbox (XInput) controller** for games.

- The user **has no Zwift hardware yet**, so everything runs against a simulator. A top design rule is that it must
  be easy to swap the simulator for real Bluetooth devices later. App code depends only on interfaces.
- The user is on Windows 11, uses .NET 7 SDK (7.0.200; 6.0 also installed, **no .NET 8**), and is Danish
  (locale formats decimals as `2,4`, so tests must be culture-invariant).

## Layout

```
src/ZwiftKit              core: ITrainer, IPlayControllers, RideSession, VirtualGearbox, Protocol/ codecs
src/ZwiftKit.Simulation   SimulatedWorld (clock + physics), SimulatedKickrCore, SimulatedZwiftPlay, Rider, Scenario
src/ZwiftKit.Gamepad      GamepadMapper (RideSession → XInput state), MappingConfig, IErgTargetPolicy (no Windows deps)
app/ZwiftKit.GamepadApp   WinForms UI (net7.0-windows) + ViGEmXboxGamepad (Nefarius.ViGEm.Client 1.21.256)
demo/ZwiftKit.Demo        console sim: interactive, or --script NDJSON [--raw] [--encrypted] [--ftms]
tests/ZwiftKit.Tests      xUnit, 62 tests
plugin/                   Trackmania Openplanet plugin (AngelScript): sends in-game road grade to the app
```

Commands: `dotnet build`, `dotnet test`, `dotnet run --project app/ZwiftKit.GamepadApp`.

## Architecture rules (keep these)

- **Swap point:** `ITrainer` + `IPlayControllers` (in `src/ZwiftKit/Abstractions.cs`). `RideSession` owns the
  virtual gearbox and shift-button mapping (left Shift = easier, right Shift = harder; gear 12 of 24 at start).
- **All byte-level protocol logic lives in `src/ZwiftKit/Protocol/`**, not in the simulator. The simulator encodes
  real bytes and decodes them with the same codecs a BLE implementation would use. A future `ZwiftKit.Ble` project
  should only do I/O. For Zwift Play it feeds bytes into `ZwiftPlayConnection` (handshake + decrypt + `PlayStatusTracker`).
- The simulator is deterministic: time only moves on `SimulatedWorld.Advance(...)`. The app/demo advance it with the wall clock.
- Unconfirmed protocol details stay **configurable** (`ZwiftPlayCryptoOptions`, `VirtualGearbox` ratio table).

## Protocol facts (from community reverse engineering, researched 2026-12)

- **Zwift service** `00000001-19ca-4651-86e5-fa29dcdd09d1`: `…0002` async notify, `…0003` SyncRx write, `…0004` SyncTx indicate.
- **Trainer (Kickr Core / Zwift Hub protocol) is NOT encrypted.** Write ASCII `RideOn` → trainer replies `RideOn`.
  `0x04` HubCommand: field 3 = ERG watts; field 4 = sim {1 wind×100, 2 incline%×100 (sint), 3 CWa×10000, 4 Crr×100000};
  field 5 = physical {2 **gear ratio×10000**, 4 bike kg×100, 5 rider kg×100}. `0x03` riding data: 1 W, 2 rpm, 3 km/h×100, 4 HR.
  Tests decode Makinolo's published example bytes exactly. Gear 1 (0.75) → `04 2A 03 10 CC 3A`.
- **Zwift Play:** keypad msg `0x07` + protobuf: 1 pad (0 = right), 2 Y/Up, 3 Z/Left, 4 A/Right, 5 B/Down, 6 On, 7 Shift
  (**0 = pressed**), 8 paddle tilt (zigzag, ±100), 9 paddle squeeze/brake (zigzag, 0..100). `0x15` idle (≈1/s), `0x19` battery.
- **Play encryption:** `RideOn 01 02`+64-byte P-256 pubkey ↔ device reply with its key; ECDH → HKDF-SHA256 (36 B, salt =
  devicePub‖appPub) → key = first 32 B, nonce prefix = last 4 B; AES-256-CCM, 4-byte tag; packet = counter(u32 LE)‖ct‖tag.
  Unconfirmed: the HKDF `info` (empty vs `"handshake data"`) and whether the salt includes the `04` point prefix.
  BikeControl uses a **plain `RideOn`** with no encryption, so try `encrypted: false` first on real hardware. Newer firmware may need unlocking in the Zwift app.
- .NET 7 can't return the raw ECDH secret, so `P256KeyPair` does the P-256 math by hand (tested against .NET's hashed ECDH).
- Sources: makinolo.com (Zwift Play 2023-10-08, trainer protocol 2024-10-20), github ajchellew/zwiftplay,
  OpenBikeControl/bikecontrol, richenip/zwift-ride-shifter-controller.

## Gamepad mapping (current behaviour, as the user specified)

- **ERG → R2 (digital):** the app puts the trainer in **ERG mode**. Target = `Erg.TargetWatts` (default 200) +
  `WattsPerGradePercent` × grade (default 0). It's re-sent to the trainer when the grade changes.
  **R2 = 255 when power ≥ target × (1 − TolerancePercent/100)** (default 10 %), otherwise 0. **One-sided**: above target is
  fine. Grade comes from `GamepadMapper.GradePercent` (set from the UI for now; will come from the game later).
  Custom rules: implement `IErgTargetPolicy`. Turning ERG mapping off returns the trainer to SIM at the current grade.
- **Paddles → LEFT stick X** (left paddle negative, right positive), with deadzone and invert. The user first said R3
  and then corrected it to the **left** stick.
- **Buttons:** configurable table, default Play Right **A → Xbox A**. Shift buttons are not mapped to the pad (they shift gears).
- Config: `%APPDATA%\ZwiftKit\gamepad-mapping.json`. The mapper returns the pad to neutral on dispose.
- Simulator in the app: a "rider output vs. ERG target" slider (`Rider.ErgOutputPercent`) to simulate falling short or surging.

## Trackmania plugin (plugin/)

- Openplanet plugin for Trackmania 2020 ("next"). Reads `VehicleState::ViewingPlayerState()` (dependency
  `VehicleState`), grade = `WorldVel.y / horizontal speed × 100` (falls back to `Dir` below 10 km/h), holds the value
  while airborne, smooths it, clamps ±25 %. Sends `grade <pct>` lines (10 Hz) over TCP to `127.0.0.1:47821`.
  The app's `GameGradeServer` (in ZwiftKit.Gamepad) listens and feeds the grade into the **Grade** box, then `GamepadMapper.GradePercent` → ERG target.
  `nocar` → grade 0. Protocol details are in `plugin/README.md`.
- **openplanet.dev returns HTTP 402 to automated fetches.** Research APIs from local sources instead:
  `%USERPROFILE%\OpenplanetNext\Openplanet.h` (engine classes, e.g. `CSceneVehicleVisState`), the bundled core
  plugins in `<game>\Openplanet\Plugins\` (plain folders; game = `C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games\Trackmania`
  on the original PC), and installed `.op` plugins in `OpenplanetNext\Plugins` (zip files; Dashboard, TrackmaniaBingo and ghosts-pp were useful).
- Confirmed API facts: `Update(float dt)` dt is in **ms**. `Net::Socket.Write(string)` **length-prefixes**, so text
  goes through a `MemoryBuffer` + `Write(buf, buf.GetSize())`. `Connect(host, uint16 port)`, then poll `IsReady()` with `yield()`.
- Loading: needs **Developer signature mode** (Settings.ini had `DeveloperMode=false`). The plugin folder is linked
  into Openplanet with a junction: `mklink /J %USERPROFILE%\OpenplanetNext\Plugins\TmZwiftGrade <repo>\plugin`.
  Compile errors go to `%USERPROFILE%\OpenplanetNext\Openplanet.log`, so grep it for "TmZwift".

## Gotchas learned the hard way

- **ViGEmBus driver** must be installed on the PC (https://github.com/nefarius/ViGEmBus/releases), otherwise the app
  falls back to `PreviewOnlyGamepad`. A fresh ViGEm pad reports garbage stick values (≈ −3300) until the first
  non-identical report, so `ViGEmXboxGamepad.CreateOrPreview` nudges an axis and then sends neutral. Keep that.
- `IVirtualGamepad` name clashes with Nefarius' type. `ViGEmXboxGamepad.cs` uses a `using` alias.
- C# version is 11 (net7): **no collection expressions `[..a, ..b]`**. Use `Bytes.Concat`.
- A running demo/app locks DLLs and breaks `dotnet build`. Close it first.
- Verifying the real XInput output: P/Invoke `xinput1_4.dll XInputGetState` from PowerShell (struct: uint packet,
  ushort buttons, byte LT, byte RT, short LX, LY, RX, RY). WinForms TrackBars don't support UIA RangeValue, so drive them
  with SendKeys (Home/End/PgUp/PgDn). Focus can jump to the DataGridView, so screenshot (PrintWindow) to confirm the state.
  The user may be using the app at the same time, so stop poking it if readings look unexpected.

## Status / possible next steps

- Done: simulator, protocols, encryption, ERG→R2, paddles→left stick, A→A, WinForms config UI, verified through XInput.
- Next (when hardware arrives): `ZwiftKit.Ble` with `Windows.Devices.Bluetooth`, implementing `ITrainer` (Zwift
  protocol) and `IPlayControllers` (via `ZwiftPlayConnection`, try unencrypted first), then a device picker in the UI.
- Done: grade from Trackmania via the plugin (`plugin/`). Verify the grade sign and size on real slopes in game.
- Consider: rate-limiting ERG updates to a real trainer (grade arrives at 10 Hz). Possibly a different ERG target policy.
- Unknown: trainer riding-data fields 5/6, Play battery `0x19` format, and an official gear table.
