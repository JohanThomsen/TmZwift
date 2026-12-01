# TmZwift Grade (Openplanet plugin)

Reads the road grade under your car in Trackmania and sends it to the TmZwift app, which uses it
to set the trainer's ERG target (`ERG target on flat` + `Change per % grade` × grade).

## Install (development)

1. **Developer signature mode:** this plugin isn't signed by Openplanet, so it only loads in Developer mode.
   In game press **F3** for the Openplanet overlay, then **Developer → Signature Mode → Developer**.
2. **Link the folder** (already done on the original PC). Openplanet loads plugin folders from
   `%USERPROFILE%\OpenplanetNext\Plugins`. Link this folder there so edits in the repo are picked up:
   ```bat
   mklink /J "%USERPROFILE%\OpenplanetNext\Plugins\TmZwiftGrade" "<repo>\plugin"
   ```
3. **Load it:** restart the game, or **Developer → Load plugin → TmZwift Grade**. After editing a `.as` file use
   **Developer → Reload plugin → TmZwift Grade**. Compile errors appear in the overlay and in
   `%USERPROFILE%\OpenplanetNext\Openplanet.log`.
4. Start the TmZwift app (`dotnet run --project app/ZwiftKit.GamepadApp`). Under **Road**, keep
   "Grade from Trackmania plugin" ticked. The plugin connects automatically and retries every 2 s.

Status window: Openplanet overlay → menu bar → **TmZwift grade**.

## How the grade is computed

- Trackmania is Y-up. Grade = vertical / horizontal × 100.
- Default: from the **direction of travel** (`WorldVel`), so the car's nose pitching under braking or on landing
  doesn't count. Below a minimum speed (default 10 km/h) it uses the car's pitch (`Dir`) instead.
- **Airborne:** holds the last value. **No car** (menu/loading): sends `nocar`, and the app goes back to flat.
- Smoothed (default 0.5 s) and clamped (default ±25 %, so loops and wall rides don't explode the target).
- All of these are settings: Openplanet → Settings → TmZwift Grade.

## Protocol (plugin → app, TCP 127.0.0.1:47821, text lines)

```
hello tmzwift-grade 1
grade 3.25
nocar
```

The decimal separator is always `.`. The app side is `GameGradeServer` in `src/ZwiftKit.Gamepad`.

## Files

| File | Purpose |
|---|---|
| `info.toml` | Plugin metadata; depends on the built-in `VehicleState` plugin |
| `Settings.as` | `[Setting]` variables |
| `Grade.as` | Grade calculation + smoothing (runs every frame in `Update`) |
| `Link.as` | TCP client and the protocol |
| `Main.as` | Send loop (`Main` coroutine), menu item, status window |
