using PulseHUD.Core.Providers;
using Xunit;

namespace PulseHUD.Core.Tests;

public class PresentMonCsvParserTests
{
    [Fact]
    public void ParsesPresentMonV2HeaderAndRows()
    {
        var parser = new PresentMonCsvParser();
        bool hdr = parser.TryParseHeader("Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,CPUStartTime,FrameTime,CPUBusy,GPUBusy");
        Assert.True(hdr);
        Assert.True(parser.IsHeaderParsed);

        bool ok = parser.TryParseRow("eldenring.exe,14520,0x00001234,DXGI,0,512,1,Hardware: Independent Flip,12.345,6.944,3.850,5.210", out var row);
        Assert.True(ok);
        Assert.Equal("eldenring.exe", row.Application);
        Assert.Equal(14520, row.ProcessId);
        Assert.Equal("Hardware: Independent Flip", row.PresentMode);
        Assert.Equal(6.944, row.MsBetweenPresents, precision: 3);
        Assert.Equal(5.210, row.MsGpuBusy, precision: 3);
        Assert.Equal(3.850, row.MsCpuBusy, precision: 3);
    }

    [Fact]
    public void HandlesNAValuesAndV1FallbackColumn()
    {
        var parser = new PresentMonCsvParser();
        Assert.True(parser.TryParseHeader("Application,ProcessID,PresentMode,MsBetweenPresents,MsGPUActive"));

        bool ok = parser.TryParseRow("valorant.exe,9001,Composed: Flip,4.167,NA", out var row);
        Assert.True(ok);
        Assert.Equal("valorant.exe", row.Application);
        Assert.Equal(9001, row.ProcessId);
        Assert.Equal(4.167, row.MsBetweenPresents, precision: 3);
        Assert.Equal(0.0, row.MsGpuBusy, precision: 3);
    }

    [Fact]
    public void RejectsMalformedRows()
    {
        var parser = new PresentMonCsvParser();
        Assert.True(parser.TryParseHeader("Application,ProcessID,PresentMode,FrameTime"));

        Assert.False(parser.TryParseRow("broken,notanint,Flip,8.0", out _));
        Assert.False(parser.TryParseRow("game.exe,123,Flip,NA", out _));
        Assert.False(parser.TryParseRow("", out _));
    }
}
