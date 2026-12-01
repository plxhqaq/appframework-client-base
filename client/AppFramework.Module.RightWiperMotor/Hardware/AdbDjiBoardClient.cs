using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Android;

namespace AppFramework.Module.RightWiperMotor.Hardware;

public sealed class AdbDjiBoardClient(IAndroidDevice androidDevice) : IBoardCommunicationClient
{
    private static readonly IReadOnlyDictionary<AdbDjiRegister, string> Hashes =
        new Dictionary<AdbDjiRegister, string>
        {
            [AdbDjiRegister.RotatingMotorCurrent] = "af55f49b",
            [AdbDjiRegister.OutputTerminalRotationalSpeed] = "2be5afbc",
            [AdbDjiRegister.PotentiometerVoltage] = "5d51cd86",
            [AdbDjiRegister.SteppingMotorSwingsOutCurrent] = "1810ba4a",
            [AdbDjiRegister.ProductLayoutControl] = "82fe565b",
            [AdbDjiRegister.RotationalVoltageControl] = "8dc4c8a0",
            [AdbDjiRegister.OutputTerminalRotationalSpeedControl] = "a65ab9b0",
            [AdbDjiRegister.ZeroHallState] = "33cdc849",
        };

    public Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
        => androidDevice?.ConnectAsync(cancellationToken)
           ?? throw new InvalidOperationException(LanguageManager.Instance["ADB_NoAndroidDevice"]);

    public Task<int> ReadInt32Async(AdbDjiRegister register, CancellationToken cancellationToken = default)
        => ReadInt32Async(register, AndroidCommandKind.Read, cancellationToken);

    public Task<int> ReadInt32Async(
        AdbDjiRegister register,
        AndroidCommandKind kind,
        CancellationToken cancellationToken = default)
        => ReadWriteAsync(register, null, kind, cancellationToken);

    public Task WriteInt32Async(AdbDjiRegister register, int value, CancellationToken cancellationToken = default)
        => WriteInt32Async(register, value, AndroidCommandKind.Write, cancellationToken);

    public Task WriteInt32Async(
        AdbDjiRegister register,
        int value,
        AndroidCommandKind kind,
        CancellationToken cancellationToken = default)
        => ReadWriteAsync(register, value, kind, cancellationToken);

    private async Task<int> ReadWriteAsync(
        AdbDjiRegister register,
        int? value,
        AndroidCommandKind kind,
        CancellationToken cancellationToken)
    {
        string hash = Hashes[register];
        string payload = value is null
            ? $"dji_mb_ctrl -S test -R diag -q 1 -g 3 -t 6 -s 3 -c 0xf8 -4 {hash}"
            : $"dji_mb_ctrl -S test -R diag -q 1 -g 3 -t 6 -s 3 -c 0xf9 -8 {ToBigEndianHex(value.Value)}{hash}";
        string output = await androidDevice.ExecuteAdbAsync(["shell", payload], kind, cancellationToken).ConfigureAwait(false);
        return ParseResponse(output);
    }

    private static int ParseResponse(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            throw InvalidResponse(LanguageManager.Instance["ADB_ResponseEmpty"], "<empty>");
        }
        if (response.Contains("operation fail", StringComparison.OrdinalIgnoreCase)
            || response.Contains("error:", StringComparison.OrdinalIgnoreCase))
        {
            throw InvalidResponse(LanguageManager.Instance["ADB_CommandFailed"], response);
        }

        int respIndex = response.IndexOf("Resp message", StringComparison.Ordinal);
        if (respIndex < 0)
        {
            throw InvalidResponse(LanguageManager.Instance["ADB_MissingResp"], response);
        }
        int dataIndex = response.IndexOf("data:", respIndex, StringComparison.Ordinal);
        if (dataIndex < 0)
        {
            throw InvalidResponse(LanguageManager.Instance["ADB_MissingData"], response);
        }

        string[] tokens = response[(dataIndex + 5)..]
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 4)
        {
            throw InvalidResponse(LanguageManager.Instance["ADB_DataTooShort"], response);
        }

        byte[] bytes = new byte[4];
        for (int i = 0; i < bytes.Length; i++)
        {
            string token = tokens[tokens.Length - 4 + i];
            if (!byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
            {
                throw InvalidResponse(
                    string.Format(LanguageManager.Instance["ADB_InvalidHex"], token),
                    response);
            }
        }
        if (!BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }
        return BitConverter.ToInt32(bytes, 0);
    }

    private static InvalidDataException InvalidResponse(string reason, string response)
        => new($"{reason}{Environment.NewLine}{string.Format(LanguageManager.Instance["ADB_RawResponse"], response)}");

    private static string ToBigEndianHex(int value)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
