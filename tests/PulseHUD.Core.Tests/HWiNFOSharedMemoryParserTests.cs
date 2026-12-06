using System.Buffers.Binary;
using System.Text;
using PulseHUD.Core.Providers;
using Xunit;

namespace PulseHUD.Core.Tests;

public class HWiNFOSharedMemoryParserTests
{
    [Fact]
    public void ParsesValidSharedMemoryBuffer()
    {
        const uint sensorSize = 264;
        const uint readingSize = 316;
        const uint sensorOffset = 44;
        const uint readingOffset = sensorOffset + sensorSize;
        var buf = new byte[readingOffset + readingSize * 2];

        // Header
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), HWiNFOSharedMemoryParser.ExpectedSignature);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), sensorOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(24, 4), sensorSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(28, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(32, 4), readingOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(36, 4), readingSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(40, 4), 2);

        // Sensor 0: Intel Core Ultra 7 270K Plus
        WriteAscii(buf, (int)sensorOffset + 8, "Intel Core Ultra 7 270K Plus: DTS");
        WriteAscii(buf, (int)sensorOffset + 136, "CPU [#0]: Intel Core Ultra 7 270K Plus");

        // Reading 0: CPU Package Temp = 62.5 C
        int r0 = (int)readingOffset;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(r0 + 0, 4), (uint)HWiNFOReadingType.Temp);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(r0 + 4, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(r0 + 8, 4), 100);
        WriteAscii(buf, r0 + 12, "CPU Package");
        WriteAscii(buf, r0 + 268, "C");
        BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(r0 + 284, 8), 62.5);

        // Reading 1: CPU Package Power = 94.2 W
        int r1 = (int)(readingOffset + readingSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(r1 + 0, 4), (uint)HWiNFOReadingType.Power);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(r1 + 4, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(r1 + 8, 4), 101);
        WriteAscii(buf, r1 + 12, "CPU Package Power");
        WriteAscii(buf, r1 + 268, "W");
        BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(r1 + 284, 8), 94.2);

        bool parsed = HWiNFOSharedMemoryParser.TryParse(buf, out var readings);
        Assert.True(parsed);
        Assert.Equal(2, readings.Count);

        Assert.Equal("CPU [#0]: Intel Core Ultra 7 270K Plus", readings[0].Group);
        Assert.Equal("CPU Package", readings[0].Name);
        Assert.Equal(62.5, readings[0].Value, precision: 2);
        Assert.Equal("°C", readings[0].Unit);

        Assert.Equal("CPU Package Power", readings[1].Name);
        Assert.Equal(94.2, readings[1].Value, precision: 2);
        Assert.Equal("W", readings[1].Unit);
    }

    [Fact]
    public void RejectsInvalidSignature()
    {
        var buf = new byte[128];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 0xDEADBEEF);
        Assert.False(HWiNFOSharedMemoryParser.TryParse(buf, out _));
    }

    private static void WriteAscii(byte[] buffer, int offset, string text)
    {
        var bytes = Encoding.Latin1.GetBytes(text);
        Array.Copy(bytes, 0, buffer, offset, bytes.Length);
        buffer[offset + bytes.Length] = 0;
    }
}
