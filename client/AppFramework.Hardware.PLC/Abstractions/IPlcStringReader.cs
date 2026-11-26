namespace AppFramework.Hardware.PLC.Abstractions;

/// <summary>PLC 定长字符串读取能力（字地址 + 字符数）。</summary>
/// <remarks><c>length</c> 是字符数而非字数；实现按 <c>(length + 1) / 2</c> 个字读取（19 字符 → 10 字）。</remarks>
public interface IPlcStringReader
{
    /// <summary>按字符数读取定长字符串。</summary>
    /// <param name="address">起始字地址（如 DM320）。</param>
    /// <param name="length">字符数；实现映射为 <c>(length + 1) / 2</c> 个字读取。</param>
    /// <param name="cancellationToken">取消标记。</param>
    Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default);
}
