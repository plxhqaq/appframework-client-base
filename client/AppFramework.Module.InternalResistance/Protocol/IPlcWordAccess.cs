namespace AppFramework.Module.InternalResistance.Protocol;

/// <summary>PLC 整字/定长字符串访问最小面（便于用假实现测协议，不依赖完整 IPlcClient）。</summary>
public interface IPlcWordAccess
{
    /// <summary>
    /// 按底层 PLC 类型生成整字地址串（基恩士 <c>DM{地址}</c>、Modbus 纯数字）。
    /// 默认实现按基恩士格式，仅供测试替身使用；生产实现必须按实际绑定类型覆盖。
    /// </summary>
    string Word(int addressStart, int offset) => $"DM{addressStart + offset}";

    Task<ushort> ReadWordAsync(string address, CancellationToken cancellationToken = default);
    Task WriteWordAsync(string address, ushort value, CancellationToken cancellationToken = default);

    /// <summary>按字符数读取定长字符串。</summary>
    /// <param name="address">起始字地址（如 DM320）。</param>
    /// <param name="length">字符数而非字数；实现映射为 <c>(length + 1) / 2</c> 个字读取。</param>
    /// <param name="cancellationToken">取消标记。</param>
    Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default);
}
