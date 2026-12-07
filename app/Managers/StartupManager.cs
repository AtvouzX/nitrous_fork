using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Nitrous.Managers;

public static class StartupManager
{
    public static readonly string CachedSchtasksPath = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
    internal const int CurrentTaskSchemaVersion = 3;
    internal const string TaskSchemaVersionKey = "StartupTaskSchemaVersion";

    public static string BuildTrayTaskXml(string exePath)
    {
        string escapedExePath = System.Security.SecurityElement.Escape(exePath) ?? string.Empty;
        return $@"<?xml version=""1.0"" encoding=""UTF-16""?><Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task""><Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers><Principals><Principal id=""Author""><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals><Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><RunOnlyIfIdle>false</RunOnlyIfIdle><Priority>4</Priority></Settings><Actions Context=""Author""><Exec><Command>{escapedExePath}</Command></Exec></Actions></Task>";
    }

    public static string BuildDashboardTaskXml(string exePath)
    {
        string escapedExePath = System.Security.SecurityElement.Escape(exePath) ?? string.Empty;
        return $@"<?xml version=""1.0"" encoding=""UTF-16""?><Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task""><Triggers><LogonTrigger><Enabled>false</Enabled></LogonTrigger></Triggers><Principals><Principal id=""Author""><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals><Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><RunOnlyIfIdle>false</RunOnlyIfIdle><Priority>4</Priority></Settings><Actions Context=""Author""><Exec><Command>{escapedExePath}</Command><Arguments>--ui</Arguments></Exec></Actions></Task>";
    }

    internal static bool UpgradeStartupTaskIfNeeded(
        string exePath,
        Func<bool>? checkTaskExists = null,
        Func<string, bool>? registerTask = null)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        if (SettingsManager.GetInt(TaskSchemaVersionKey, 0) >= CurrentTaskSchemaVersion) return false;

        bool exists = (checkTaskExists ?? CheckStartupTask)();
        if (!exists)
        {
            SettingsManager.Save(TaskSchemaVersionKey, CurrentTaskSchemaVersion);
            return false;
        }

        bool registered = registerTask != null ? registerTask(exePath) : ToggleStartupTask(true, exePath);
        if (registered)
        {
            SettingsManager.Save(TaskSchemaVersionKey, CurrentTaskSchemaVersion);
        }
        return registered;
    }

    public static bool CheckStartupTask()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(CachedSchtasksPath, "/query /tn \"Nitrous\"") { CreateNoWindow = true, UseShellExecute = false });
            p?.WaitForExit();
            return p != null && p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            LogManager.Warn($"CheckStartupTask failed: {ex.Message}", "Startup");
            return false;
        }
    }

    public static bool ToggleStartupTask(bool enable, string exePath)
    {
        try
        {
            if (enable)
            {
                string xml = BuildTrayTaskXml(exePath);
                string tempFile = Path.GetTempFileName();
                try
                {
                    File.WriteAllText(tempFile, xml, Encoding.Unicode);
                    using var p = Process.Start(new ProcessStartInfo(CachedSchtasksPath, $"/create /tn \"Nitrous\" /xml \"{tempFile}\" /f") { CreateNoWindow = true, UseShellExecute = false });
                    p?.WaitForExit();

                    string xmlDashboard = BuildDashboardTaskXml(exePath);
                    File.WriteAllText(tempFile, xmlDashboard, Encoding.Unicode);
                    using var p2 = Process.Start(new ProcessStartInfo(CachedSchtasksPath, $"/create /tn \"Nitrous_Dashboard\" /xml \"{tempFile}\" /f") { CreateNoWindow = true, UseShellExecute = false });
                    p2?.WaitForExit();

                    bool success = p != null && p.ExitCode == 0;
                    if (success)
                    {
                        SettingsManager.Save(TaskSchemaVersionKey, CurrentTaskSchemaVersion);
                    }
                    LogManager.Info($"ToggleStartupTask(true) completed. Success: {success}", "Startup");
                    return success;
                }
                finally
                {
                    try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
                }
            }
            else
            {
                using var p = Process.Start(new ProcessStartInfo(CachedSchtasksPath, "/delete /tn \"Nitrous\" /f") { CreateNoWindow = true, UseShellExecute = false });
                p?.WaitForExit();
                using var p2 = Process.Start(new ProcessStartInfo(CachedSchtasksPath, "/delete /tn \"Nitrous_Dashboard\" /f") { CreateNoWindow = true, UseShellExecute = false });
                p2?.WaitForExit();

                bool success = p != null && p.ExitCode == 0;
                LogManager.Info($"ToggleStartupTask(false) completed. Success: {success}", "Startup");
                return success;
            }
        }
        catch (Exception ex)
        {
            LogManager.Error($"ToggleStartupTask({enable}) failed: {ex.Message}", ex, "Startup");
            return false;
        }
    }
}
