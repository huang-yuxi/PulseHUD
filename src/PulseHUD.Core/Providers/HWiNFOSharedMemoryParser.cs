using System.Buffers.Binary;
using System.Text;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Providers;

public enum HWiNFOReadingType : uint
{
    None = 0,
    Temp = 1,
    Volt = 2,
    Fan = 3,
    Current = 4,
    Power = 5,
    Clock = 6,
    Usage = 7,
    Other = 8
}

/// <summary>
/// Pure binary parser for HWiNFO64 Shared Memory (Global\HWiNFO_SENS_SM2).
/// </summary>
public static class HWiNFOSharedMemoryParser
{
    public const uint ExpectedSignature = 0x53695748; // "HWiS"
    public const int HeaderSize = 44;

    public static bool TryParse(ReadOnlySpan<byte> buffer, out List<ExtraSensorReading> readings)
    {
        readings = new List<ExtraSensorReading>();
        if (buffer.Length < HeaderSize) return false;

        uint signature = BinaryPrimitives.ReadUInt32LittleEndian(buffer[0..4]);
        if (signature != ExpectedSignature) return false;

        // 4..8 dwVersion, 8..12 dwRevision, 12..20 poll_time
        uint sensorOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer[20..24]);
        uint sensorSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer[24..28]);
        uint sensorCount = BinaryPrimitives.ReadUInt32LittleEndian(buffer[28..32]);
        uint readingOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer[32..36]);
        uint readingSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer[36..40]);
        uint readingCount = BinaryPrimitives.ReadUInt32LittleEndian(buffer[40..44]);

        if (sensorSize < 264 || readingSize < 316) return false;
        if (sensorCount > 2048 || readingCount > 16384) return false;

        var sensorNames = new string[sensorCount];
        for (uint i = 0; i < sensorCount; i++)
        {
            long pos = sensorOffset + (long)i * sensorSize;
            if (pos < 0 || pos + 264 > buffer.Length) break;

            // [0..4] dwSensorID, [4..8] dwSensorInst, [8..136] szSensorNameOrig, [136..264] szSensorNameUser
            string userName = ReadNullTerminatedString(buffer.Slice((int)pos + 136, 128));
            string origName = ReadNullTerminatedString(buffer.Slice((int)pos + 8, 128));
            sensorNames[i] = string.IsNullOrWhiteSpace(userName) ? origName : userName;
        }

        for (uint j = 0; j < readingCount; j++)
        {
            long pos = readingOffset + (long)j * readingSize;
            if (pos < 0 || pos + 316 > buffer.Length) break;

            var slice = buffer.Slice((int)pos, (int)Math.Min(readingSize, buffer.Length - pos));
            uint typeRaw = BinaryPrimitives.ReadUInt32LittleEndian(slice[0..4]);
            uint sensorIndex = BinaryPrimitives.ReadUInt32LittleEndian(slice[4..8]);
            uint readingId = BinaryPrimitives.ReadUInt32LittleEndian(slice[8..12]);

            string origLabel = ReadNullTerminatedString(slice.Slice(12, 128));
            string userLabel = ReadNullTerminatedString(slice.Slice(140, 128));
            string unit = ReadNullTerminatedString(slice.Slice(268, 16));
            double value = BinaryPrimitives.ReadDoubleLittleEndian(slice.Slice(284, 8));

            if (double.IsNaN(value) || double.IsInfinity(value)) continue;

            string group = sensorIndex < sensorNames.Length ? sensorNames[sensorIndex] : "HWiNFO";
            string label = string.IsNullOrWhiteSpace(userLabel) ? origLabel : userLabel;
            if (string.IsNullOrWhiteSpace(label)) continue;

            // Normalize unit encoding quirks (e.g. legacy degree sign)
            if (typeRaw == (uint)HWiNFOReadingType.Temp) unit = "°C";
            else if (unit == "Yes/No") continue;

            readings.Add(new ExtraSensorReading(
                Id: $"HWINFO:{sensorIndex}:{readingId}",
                Source: "HWiNFO",
                Group: group,
                Name: label,
                Value: value,
                Unit: unit));
        }

        return readings.Count > 0;
    }

    private static string ReadNullTerminatedString(ReadOnlySpan<byte> bytes)
    {
        int zero = bytes.IndexOf((byte)0);
        var valid = zero >= 0 ? bytes[..zero] : bytes;
        return Encoding.Latin1.GetString(valid).Trim();
    }
}
