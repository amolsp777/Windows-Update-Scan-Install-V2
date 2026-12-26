using System.IO;
using System.ServiceProcess;
using Microsoft.Win32;

namespace PatchConsole.Services;

public sealed class HealthSnapshot
{
    public string DiskText { get; init; } = "";
    public bool DiskOk { get; init; }
    public string ServiceText { get; init; } = "";
    public bool ServicesOk { get; init; }
    public string RebootText { get; init; } = "";
    public bool RebootPending { get; init; }
}

public static class SystemHealth
{
    public static HealthSnapshot Read()
    {
        var disk = ReadDisk();
        var services = ReadServices();
        var reboot = ReadReboot();
        return new HealthSnapshot
        {
            DiskText = disk.Text,
            DiskOk = disk.Ok,
            ServiceText = services.Text,
            ServicesOk = services.Ok,
            RebootText = reboot.Text,
            RebootPending = reboot.Pending
        };
    }

    public static string StartUpdateServices()
    {
        var errors = new List<string>();
        foreach (var name in new[] { "wuauserv", "bits", "cryptsvc" })
        {
            try
            {
                using var service = new ServiceController(name);
                if (service.Status == ServiceControllerStatus.Running) continue;
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
            }
            catch (Exception ex)
            {
                errors.Add(name + ": " + ex.Message);
            }
        }
        return errors.Count == 0 ? "Update services are running." : string.Join(" ", errors);
    }

    private static (string Text, bool Ok) ReadDisk()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(root);
            var freeGb = drive.AvailableFreeSpace / (1024d * 1024d * 1024d);
            var totalGb = drive.TotalSize / (1024d * 1024d * 1024d);
            var pct = totalGb <= 0 ? 0 : freeGb / totalGb * 100;
            var ok = freeGb >= 10;
            return ($"Disk {drive.Name.TrimEnd('\\')}  {freeGb:0.0} GB free ({pct:0}%)", ok);
        }
        catch (Exception ex)
        {
            return ("Disk check failed: " + ex.Message, false);
        }
    }

    private static (string Text, bool Ok) ReadServices()
    {
        var parts = new List<string>();
        var ok = true;
        foreach (var name in new[] { "wuauserv", "bits", "cryptsvc" })
        {
            try
            {
                using var service = new ServiceController(name);
                var running = service.Status == ServiceControllerStatus.Running;
                if (!running) ok = false;
                parts.Add(name + " " + (running ? "running" : service.Status.ToString().ToLowerInvariant()));
            }
            catch
            {
                ok = false;
                parts.Add(name + " missing");
            }
        }
        return (ok ? "Services running" : "Services: " + string.Join(", ", parts), ok);
    }

    private static (string Text, bool Pending) ReadReboot()
    {
        var reasons = new List<string>();
        if (KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")) reasons.Add("CBS");
        if (KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")) reasons.Add("Windows Update");
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            if (key?.GetValue("PendingFileRenameOperations") is string[] pending && pending.Length > 0) reasons.Add("file rename");
        }
        catch { /* registry read is best effort */ }

        return reasons.Count == 0
            ? ("No reboot pending", false)
            : ("Reboot pending: " + string.Join(", ", reasons), true);
    }

    private static bool KeyExists(string path)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }
}
