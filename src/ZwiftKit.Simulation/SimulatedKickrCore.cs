using ZwiftKit.Protocol;

namespace ZwiftKit.Simulation;

/// <summary>
/// A Wahoo Kickr Core with a Zwift Cog, simulated with simple road physics.
/// Like the real trainer it exposes FTMS, Cycling Power and the (unencrypted) Zwift
/// trainer protocol. Commands are encoded to real bytes and handled as the trainer would;
/// data goes out as real notification bytes and is decoded with the same codecs a
/// Bluetooth implementation would use.
/// </summary>
public sealed class SimulatedKickrCore : ITrainer
{
    public const string DeviceName = "KICKR CORE (sim)";
    public const double MaxErgWatts = 1800;      // Kickr Core spec
    public const double WheelCircumferenceM = 2.105; // 700x25c
    const double G = 9.80665;

    readonly SimulatedWorld _world;
    readonly Random _rng;
    double _drivePower;
    double _nextDataAt;
    bool _ftmsControlGranted;

    internal SimulatedKickrCore(SimulatedWorld world, int seed)
    {
        _world = world;
        _rng = new Random(seed);
        _nextDataAt = world.Options.TrainerDataIntervalSeconds;
    }

    public event EventHandler<TrainerSample>? DataReceived;
    public event EventHandler<RawNotification>? RawNotificationReceived;

    // ---- Trainer state (what the "firmware" currently believes) ----
    public TrainerMode Mode { get; private set; } = TrainerMode.Sim;
    public SimulationParameters Simulation { get; private set; } = new(0);
    public double ErgTargetWatts { get; private set; }
    public double VirtualGearRatio { get; private set; } = VirtualGearbox.ZwiftDefaultRatios[11];

    /// <summary>True once a client has sent "RideOn" on the Zwift service.</summary>
    public bool HubConnected { get; private set; }

    /// <summary>Weights sent by the app (PhysicalParam). When null, the simulated rider's own masses are used.</summary>
    public double? BikeWeightKg { get; private set; }
    public double? RiderWeightKg { get; private set; }

    // ---- Physical state ----
    public double SpeedMps { get; private set; }
    public double CadenceRpm { get; private set; }
    public double PowerWatts { get; private set; }
    public double DistanceM { get; private set; }
    public double CrankRevolutions { get; private set; }
    public double WheelRevolutions { get; private set; }
    double _lastCrankEventS, _lastWheelEventS;

    double TotalMassKg => (RiderWeightKg ?? _world.Rider.RiderMassKg) + (BikeWeightKg ?? _world.Rider.BikeMassKg);
    bool UseHub => _world.Options.TrainerProtocol == TrainerControlProtocol.ZwiftHub;

    // ---- ITrainer (app side): encode real control bytes, then "receive" them as the trainer ----

    public Task SetErgModeAsync(double targetWatts, CancellationToken ct = default)
    {
        if (UseHub) WriteZwift(ZwiftHubProtocol.EncodeCommand(new(PowerTargetWatts: (uint)Math.Clamp(Math.Round(targetWatts), 0, MaxErgWatts))));
        else WriteFtms(Ftms.EncodeSetTargetPower(targetWatts));
        return Task.CompletedTask;
    }

    public Task SetSimulationAsync(SimulationParameters p, CancellationToken ct = default)
    {
        if (UseHub) WriteZwift(ZwiftHubProtocol.EncodeCommand(new(Simulation: new(p.GradePercent, p.WindSpeedMps, p.WindResistanceKgPerM, p.Crr))));
        else WriteFtms(Ftms.EncodeSetIndoorBikeSimulation(p));
        return Task.CompletedTask;
    }

    public Task SetVirtualGearRatioAsync(double ratio, CancellationToken ct = default)
    {
        // There is no FTMS command for this; it always goes over the Zwift protocol.
        WriteZwift(ZwiftHubProtocol.EncodeGearRatio(ratio));
        return Task.CompletedTask;
    }

    void WriteZwift(byte[] command)
    {
        if (!HubConnected) WriteZwiftControlPoint(ZwiftHubProtocol.RideOn.ToArray());
        WriteZwiftControlPoint(command);
    }

    void WriteFtms(byte[] command)
    {
        if (!_ftmsControlGranted) WriteControlPoint(Ftms.EncodeRequestControl());
        WriteControlPoint(command);
    }

    // ---- Trainer side: what the firmware does with incoming writes ----

    /// <summary>A client wrote to the Zwift SyncRx characteristic.</summary>
    public void WriteZwiftControlPoint(byte[] data)
    {
        if (ZwiftHubProtocol.IsRideOn(data))
        {
            HubConnected = true;
            Notify(BleUuids.ZwiftSyncTx, ZwiftHubProtocol.RideOn.ToArray());
            return;
        }
        if (!HubConnected || !ZwiftHubProtocol.TryDecodeCommand(data, out var c)) return;

        if (c.PowerTargetWatts is { } watts)
        {
            Mode = TrainerMode.Erg;
            ErgTargetWatts = Math.Clamp(watts, 0, MaxErgWatts);
        }
        if (c.Simulation is { } s)
        {
            Mode = TrainerMode.Sim;
            // CWa is treated as the same quantity as FTMS's wind resistance coefficient (only the scale differs).
            Simulation = new SimulationParameters(Math.Clamp(s.InclinePercent, -20, 20), s.WindMps, s.Crr, s.CWa);
        }
        if (c.Physical is { } ph)
        {
            if (ph.GearRatio is { } ratio && ratio > 0) VirtualGearRatio = ratio;
            if (ph.BikeWeightKg is { } bike && bike > 0) BikeWeightKg = bike;
            if (ph.RiderWeightKg is { } rider && rider > 0) RiderWeightKg = rider;
        }
    }

    /// <summary>A client wrote to the FTMS control point.</summary>
    public void WriteControlPoint(byte[] data)
    {
        switch (Ftms.DecodeControlPoint(data))
        {
            case Ftms.RequestControlCommand:
                _ftmsControlGranted = true;
                break;
            case Ftms.SetTargetPowerCommand c:
                Mode = TrainerMode.Erg;
                ErgTargetWatts = Math.Clamp(c.Watts, 0, MaxErgWatts);
                break;
            case Ftms.SetSimulationCommand c:
                Mode = TrainerMode.Sim;
                Simulation = c.Parameters with { GradePercent = Math.Clamp(c.Parameters.GradePercent, -20, 20) };
                break;
        }
        Notify(BleUuids.FitnessMachineControlPoint, Ftms.EncodeResponse(data[0]));
    }

    // ---- Physics ----

    double ResistanceForce(double v)
    {
        var p = Simulation;
        double m = TotalMassKg;
        double theta = Math.Atan(p.GradePercent / 100);
        double air = v + p.WindSpeedMps;
        return m * G * (Math.Sin(theta) + p.Crr * Math.Cos(theta)) + p.WindResistanceKgPerM * air * Math.Abs(air);
    }

    internal void Step(double t, double dt)
    {
        var rider = _world.Rider;
        double m = TotalMassKg;
        double v = SpeedMps;
        double vEff = Math.Max(v, 0.5);
        double fRes = ResistanceForce(v);
        double fDrive;
        double metresPerCrank = VirtualGearRatio * WheelCircumferenceM;

        if (!rider.IsPedaling)
        {
            fDrive = 0;
            _drivePower = 0;
        }
        else if (Mode == TrainerMode.Erg)
        {
            // The trainer forces this power; virtual speed follows from road physics.
            double ergPower = ErgTargetWatts * Math.Max(0, rider.ErgOutputPercent) / 100;
            _drivePower += (ergPower - _drivePower) * Math.Min(1, dt / 1.0);
            fDrive = _drivePower / vEff;
        }
        else if (rider.Behavior == RiderBehavior.HoldPower)
        {
            _drivePower += (rider.TargetPowerWatts - _drivePower) * Math.Min(1, dt / rider.ResponseSeconds);
            fDrive = _drivePower / vEff;
        }
        else // HoldCadence: push as hard as needed to keep cadence in the current gear
        {
            double vTarget = rider.TargetCadenceRpm / 60 * metresPerCrank;
            double accelWanted = Math.Min((vTarget - v) / rider.ResponseSeconds, rider.MaxAccelerationMps2);
            double surgeForce = Math.Min(m * accelWanted, rider.MaxSurgeWatts / vEff);
            fDrive = Math.Clamp(fRes + surgeForce, 0, rider.MaxPowerWatts / vEff);
            _drivePower = fDrive * vEff;
        }

        double a = (fDrive - fRes) / m;
        double vNew = Math.Max(0, v + a * dt);
        SpeedMps = vNew;
        DistanceM += vNew * dt;

        double cadence;
        if (!rider.IsPedaling) cadence = 0;
        else if (Mode == TrainerMode.Erg) cadence = CadenceRpm + (rider.TargetCadenceRpm - CadenceRpm) * Math.Min(1, dt / rider.ResponseSeconds);
        else cadence = vNew / metresPerCrank * 60; // legs are coupled to the flywheel
        CadenceRpm = cadence;

        double noise = 1 + _world.Options.PowerNoisePercent / 100 * Gaussian();
        PowerWatts = rider.IsPedaling ? Math.Max(0, _drivePower * noise) : 0;

        CrankRevolutions = Accumulate(CrankRevolutions, cadence / 60 * dt, t, dt, ref _lastCrankEventS);
        WheelRevolutions = Accumulate(WheelRevolutions, vNew * dt / WheelCircumferenceM, t, dt, ref _lastWheelEventS);
    }

    /// <summary>Called by the world after the clock has advanced; notifies data when due.</summary>
    internal void EmitIfDue(double now)
    {
        if (now < _nextDataAt - 1e-9) return;
        _nextDataAt += _world.Options.TrainerDataIntervalSeconds;
        EmitData();
    }

    /// <summary>Accumulates revolutions and interpolates the time of the last whole revolution.</summary>
    static double Accumulate(double revs, double delta, double t, double dt, ref double lastEventS)
    {
        double next = revs + delta;
        if (delta > 0 && Math.Floor(next) > Math.Floor(revs))
            lastEventS = t + dt * (Math.Floor(next) - revs) / delta;
        return next;
    }

    void EmitData()
    {
        int power = (int)Math.Round(PowerWatts);
        Notify(BleUuids.IndoorBikeData, Ftms.EncodeIndoorBikeData(SpeedMps * 3.6, CadenceRpm, power));
        Notify(BleUuids.CyclingPowerMeasurement, CyclingPower.Encode(new CyclingPower.Measurement(
            power,
            (uint)(long)Math.Floor(WheelRevolutions),
            (ushort)((long)Math.Round(_lastWheelEventS * 2048) & 0xFFFF),
            (ushort)((long)Math.Floor(CrankRevolutions) & 0xFFFF),
            (ushort)((long)Math.Round(_lastCrankEventS * 1024) & 0xFFFF))));
        if (HubConnected)
        {
            Notify(BleUuids.ZwiftAsyncNotify, ZwiftHubProtocol.EncodeRidingData(new ZwiftHubProtocol.RidingData(
                (uint)Math.Max(0, power), (uint)Math.Round(CadenceRpm), SpeedMps * 3.6, 0)));
        }
    }

    void Notify(Guid characteristic, byte[] data)
    {
        var now = _world.Time;
        RawNotificationReceived?.Invoke(this, new RawNotification(now, DeviceName, characteristic, data));

        // Decode exactly like a real BLE client would: Zwift riding data when using the
        // Zwift protocol, otherwise FTMS Indoor Bike Data.
        if (UseHub && HubConnected)
        {
            if (characteristic == BleUuids.ZwiftAsyncNotify && ZwiftHubProtocol.TryDecodeRidingData(data, out var r))
                DataReceived?.Invoke(this, new TrainerSample(now, r.SpeedKmh, r.CadenceRpm, (int)r.PowerWatts));
        }
        else if (characteristic == BleUuids.IndoorBikeData)
        {
            var d = Ftms.DecodeIndoorBikeData(data);
            DataReceived?.Invoke(this, new TrainerSample(now, d.SpeedKmh ?? 0, d.CadenceRpm ?? 0, d.PowerWatts ?? 0));
        }
    }

    double Gaussian()
    {
        double u1 = 1 - _rng.NextDouble(), u2 = _rng.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
