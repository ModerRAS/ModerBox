using System;

namespace ModerBox.RoutingConverter.Internal;

internal static class ThermalSnapshotGuard
{
    public static void Validate(ThermalImageSnapshot? snapshot, string paramName)
    {
        if (snapshot == null)
            throw new ArgumentException("热像快照不能为 null。", paramName);
        if (snapshot.Width <= 0 || snapshot.Height <= 0)
            throw new ArgumentException($"热像快照尺寸无效：Width={snapshot.Width}, Height={snapshot.Height}（必须都大于 0）。", paramName);
        if (snapshot.Temperatures == null)
            throw new ArgumentException("热像快照 Temperatures 不能为 null。", paramName);
        long expected = (long)snapshot.Width * snapshot.Height;
        if (snapshot.Temperatures.LongLength != expected)
            throw new ArgumentException($"热像快照温度数组长度 {snapshot.Temperatures.LongLength} 与 Width*Height={expected} 不一致。", paramName);
        if (snapshot.RawData == null)
            throw new ArgumentException("热像快照 RawData 不能为 null（可为空数组）。", paramName);
    }
}
