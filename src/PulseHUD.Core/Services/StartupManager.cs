using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace PulseHUD.Core.Services;

public sealed record StartupToggleResult(bool Success, bool IsEnabled, string Message);

/// <summary>
/// Manages a Windows Task Scheduler logon task ("PulseHUD") with RunLevel=HighestAvailable
/// so PulseHUD starts automatically on every Windows boot with full PresentMon ETW,
/// PawnIO CPU sensors, and NVML OC privileges — with zero UAC prompt.
/// </summary>
public static class StartupManager
{
    public const string TaskName = "PulseHUD";

    public static bool IsEnabled()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.WaitForExit(3000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static StartupToggleResult SetEnabled(bool enable, string? executablePath = null)
    {
        string exe = string.IsNullOrWhiteSpace(executablePath)
            ? (Environment.ProcessPath ?? string.Empty)
            : executablePath;

        if (enable && (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)))
        {
            return new StartupToggleResult(false, IsEnabled(), "Could not resolve PulseHUD.exe path.");
        }

        bool elevated = CheckIsElevated();

        if (!enable)
        {
            int rc = RunSchtasks($"/Delete /TN \"{TaskName}\" /F", requireElevation: !elevated);
            bool stillOn = IsEnabled();
            return rc == 0 || !stillOn
                ? new StartupToggleResult(true, false, "Disabled Windows startup task.")
                : new StartupToggleResult(false, stillOn, $"Failed to remove startup task (exit code {rc}).");
        }

        string workDir = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory;
        string userId = GetCurrentUserId();
        string xml = BuildTaskXml(exe, workDir, userId);

        string tempXml = Path.Combine(Path.GetTempPath(), $"PulseHUD_Task_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tempXml, xml, Encoding.Unicode);
            int rc = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{tempXml}\" /F", requireElevation: !elevated);
            bool nowOn = IsEnabled();
            return rc == 0 || nowOn
                ? new StartupToggleResult(true, true, $"Enabled: launches elevated at Windows logon ({exe}).")
                : new StartupToggleResult(false, nowOn, $"Failed to register startup task (exit code {rc}). Run PulseHUD as Admin and retry.");
        }
        catch (Exception ex)
        {
            return new StartupToggleResult(false, IsEnabled(), $"Startup setup cancelled or failed: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
        }
    }

    public static string BuildTaskXml(string executablePath, string workingDirectory, string userId)
    {
        string escExe = SecurityElement.Escape(executablePath) ?? executablePath;
        string escDir = SecurityElement.Escape(workingDirectory) ?? workingDirectory;
        string escUser = SecurityElement.Escape(userId) ?? userId;

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Starts PulseHUD performance overlay automatically at logon with elevated privileges (no UAC prompt).</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{escUser}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{escUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escExe}</Command>
                  <WorkingDirectory>{escDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private static int RunSchtasks(string arguments, bool requireElevation)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            Arguments = arguments,
            UseShellExecute = requireElevation,
            CreateNoWindow = !requireElevation,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (requireElevation)
        {
            psi.Verb = "runas";
        }
        else
        {
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
        }

        using var proc = Process.Start(psi);
        if (proc == null) return -1;
        proc.WaitForExit(10000);
        return proc.ExitCode;
    }

    private static string GetCurrentUserId()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return id.Name;
        }
        catch
        {
            return $"{Environment.UserDomainName}\\{Environment.UserName}";
        }
    }

    private static bool CheckIsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
