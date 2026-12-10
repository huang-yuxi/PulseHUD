using System.Diagnostics.Eventing.Reader;

namespace PulseHUD.Core.Services;

/// <summary>
/// Watches the Windows System Event Log for GPU driver resets (Event ID 4101 / 4109, nvlddmkm 13/14/153,
/// WHEA 17/18/19) strictly filtered by timestamp so previous events are never misattributed.
/// </summary>
public static class WindowsTdrWatcher
{
    public static (bool Detected, string Summary) CheckForDriverResetSince(DateTimeOffset sinceUtc)
    {
        try
        {
            string iso = sinceUtc.AddMilliseconds(-500).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string xpath =
                $"*[System[((EventID=4101 or EventID=4109) or " +
                $"(Provider[@Name='nvlddmkm'] and (EventID=13 or EventID=14 or EventID=153)) or " +
                $"(Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=17 or EventID=18 or EventID=19))) " +
                $"and TimeCreated[@SystemTime>='{iso}']]]";

            var query = new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var ev = reader.ReadEvent();
            if (ev != null)
            {
                string provider = ev.ProviderName ?? "System";
                return (true, $"Windows Event {ev.Id} ({provider}) at {ev.TimeCreated:HH:mm:ss}");
            }
        }
        catch
        {
            // Non-fatal if Event Log service is inaccessible
        }

        return (false, string.Empty);
    }
}
