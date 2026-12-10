using System.Text.Json;

namespace PulseHUD.StressWorker;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    private static int Main(string[] args)
    {
        Console.Out.Flush();
        string mode = GetArg(args, "--mode") ?? "self-test";
        int duration = int.TryParse(GetArg(args, "--duration"), out int d) ? d : 12;
        int trials = int.TryParse(GetArg(args, "--trials"), out int t) ? t : 15;
        int bufferMb = int.TryParse(GetArg(args, "--buffer-mb"), out int b) ? b : 512;
        bool adaptive = !string.Equals(GetArg(args, "--adaptive"), "false", StringComparison.OrdinalIgnoreCase);

        try
        {
            if (mode.Equals("tensor", StringComparison.OrdinalIgnoreCase))
            {
                var tensor = CudaTensorStressRunner.RunTensorStressAndVerify(durationSeconds: duration, EmitHeartbeat);
                EmitResult(tensor);
                return tensor.Passed ? 0 : (tensor.ChecksumErrors > 0 ? 2 : 3);
            }

            using var runner = new D3D12StressRunner();
            EmitHeartbeat($"Initialized D3D12 on {runner.AdapterName} (mode={mode})");

            if (mode.Equals("self-test", StringComparison.OrdinalIgnoreCase))
            {
                var vram = runner.RunVramBandwidthAndVerify(trials: 10, bufferMbPerSide: bufferMb, EmitHeartbeat);
                EmitResult(vram);
                var dxr = runner.RunDxrGamingStress(durationSeconds: 6, adaptiveTransients: true, EmitHeartbeat);
                EmitResult(dxr);
                var tensor = CudaTensorStressRunner.RunTensorStressAndVerify(durationSeconds: 5, EmitHeartbeat);
                EmitResult(tensor);
                return vram.Passed && dxr.Passed && tensor.Passed ? 0 : 2;
            }
            else if (mode.Equals("vram", StringComparison.OrdinalIgnoreCase))
            {
                var vram = runner.RunVramBandwidthAndVerify(trials: trials, bufferMbPerSide: bufferMb, EmitHeartbeat);
                EmitResult(vram);
                return vram.Passed ? 0 : (vram.ChecksumErrors > 0 ? 2 : 3);
            }
            else if (mode.Equals("dxr", StringComparison.OrdinalIgnoreCase))
            {
                var dxr = runner.RunDxrGamingStress(durationSeconds: duration, adaptiveTransients: adaptive, EmitHeartbeat);
                EmitResult(dxr);
                return dxr.Passed ? 0 : (dxr.ChecksumErrors > 0 ? 2 : 3);
            }
            else if (mode.Equals("graphics", StringComparison.OrdinalIgnoreCase))
            {
                var gfx = runner.RunGraphicsStress(durationSeconds: duration, adaptiveTransients: adaptive, EmitHeartbeat);
                EmitResult(gfx);
                return gfx.Passed ? 0 : 3;
            }
            else if (mode.Equals("presoak", StringComparison.OrdinalIgnoreCase))
            {
                var soak = runner.RunDxrGamingStress(durationSeconds: duration, adaptiveTransients: false, EmitHeartbeat);
                EmitResult(soak);
                return soak.Passed ? 0 : 3;
            }
            else
            {
                EmitError($"Unknown mode: {mode}");
                return 1;
            }
        }
        catch (Exception ex)
        {
            EmitError(ex.Message);
            bool isDeviceLost = ex.Message.Contains("DEVICE_REMOVED", StringComparison.OrdinalIgnoreCase) ||
                                ex.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase);
            return isDeviceLost ? 3 : 4;
        }
    }

    private static void EmitHeartbeat(string message)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { type = "heartbeat", ts = DateTimeOffset.UtcNow, message }, JsonOpts));
        Console.Out.Flush();
    }

    private static void EmitResult(StressStepOutcome outcome)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { type = "result", data = outcome }, JsonOpts));
        Console.Out.Flush();
    }

    private static void EmitError(string error)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { type = "error", message = error }, JsonOpts));
        Console.Out.Flush();
    }

    private static string? GetArg(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
