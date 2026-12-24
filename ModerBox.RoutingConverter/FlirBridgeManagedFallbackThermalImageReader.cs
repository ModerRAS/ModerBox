using System;

namespace ModerBox.RoutingConverter;

/// <summary>
/// 默认热像读取策略：先使用已验证的 FLIR 原生 SDK 进程桥，保持原程序的温度、元数据与 GetData 行为；
/// 桥缺失、平台不支持或原生读取失败时，回退到上游纯托管 <see cref="FlirManagedThermalImageReader"/>。
/// 两个后端均失败时抛 <see cref="ThermalImageReadException"/>，消息和内部异常保留两边的失败原因。
/// </summary>
public sealed class FlirBridgeManagedFallbackThermalImageReader : IThermalImageReader
{
    private readonly IThermalImageReader _bridgeReader;
    private readonly IThermalImageReader _managedReader;

    /// <summary>创建读取器；bridgeReader/managedReader 为 null 时分别使用原生桥和纯托管默认实现（便于测试注入）。</summary>
    public FlirBridgeManagedFallbackThermalImageReader(IThermalImageReader? bridgeReader = null, IThermalImageReader? managedReader = null)
    {
        _bridgeReader = bridgeReader ?? new FlirBridgeThermalImageReader();
        _managedReader = managedReader ?? new FlirManagedThermalImageReader();
    }

    /// <summary>原生优先，失败后尝试纯托管；错误文件不吞掉失败，而是将两个后端的错误一起抛出。</summary>
    public ThermalImageSnapshot Read(string thermalImagePath)
    {
        Exception bridgeError;
        try
        {
            return _bridgeReader.Read(thermalImagePath)
                ?? throw new InvalidOperationException("原生 SDK 读取器返回 null。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            bridgeError = ex;
        }

        try
        {
            return _managedReader.Read(thermalImagePath)
                ?? throw new InvalidOperationException("纯托管读取器返回 null。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ThermalImageReadException(
                $"热像图读取失败。原生 SDK 桥：{bridgeError.Message}；纯托管 FLIR 回退：{ex.Message}",
                new AggregateException(bridgeError, ex));
        }
    }
}
