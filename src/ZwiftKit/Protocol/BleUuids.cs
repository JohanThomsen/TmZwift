namespace ZwiftKit.Protocol;

/// <summary>GATT UUIDs a real Bluetooth implementation subscribes to / writes.</summary>
public static class BleUuids
{
    public static Guid FromShort(ushort id) => new($"0000{id:x4}-0000-1000-8000-00805f9b34fb");

    // Fitness Machine Service (Kickr Core)
    public static readonly Guid FitnessMachineService = FromShort(0x1826);
    public static readonly Guid IndoorBikeData = FromShort(0x2AD2);
    public static readonly Guid FitnessMachineControlPoint = FromShort(0x2AD9);

    // Cycling Power Service (Kickr Core)
    public static readonly Guid CyclingPowerService = FromShort(0x1818);
    public static readonly Guid CyclingPowerMeasurement = FromShort(0x2A63);

    // Zwift Play (reverse-engineered, see ZwiftPlayProtocol)
    public static readonly Guid ZwiftService = new("00000001-19ca-4651-86e5-fa29dcdd09d1");
    public static readonly Guid ZwiftAsyncNotify = new("00000002-19ca-4651-86e5-fa29dcdd09d1");
    public static readonly Guid ZwiftSyncRx = new("00000003-19ca-4651-86e5-fa29dcdd09d1");
    public static readonly Guid ZwiftSyncTx = new("00000004-19ca-4651-86e5-fa29dcdd09d1");

    public static string Name(Guid uuid) =>
        uuid == IndoorBikeData ? "IndoorBikeData" :
        uuid == FitnessMachineControlPoint ? "FtmsControlPoint" :
        uuid == CyclingPowerMeasurement ? "CyclingPowerMeasurement" :
        uuid == ZwiftAsyncNotify ? "ZwiftAsync" :
        uuid == ZwiftSyncRx ? "ZwiftSyncRx" :
        uuid == ZwiftSyncTx ? "ZwiftSyncTx" :
        uuid.ToString();
}
