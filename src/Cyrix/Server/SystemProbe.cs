using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Cyrix.Infrastructure;
using Cyrix.Shared;
using Microsoft.Win32;

namespace Cyrix.Server;

public sealed class SystemProbe
{
    private readonly object _gate = new();
    private ulong _previousIdle;
    private ulong _previousKernel;
    private ulong _previousUser;
    private long _previousReceived;
    private long _previousSent;
    private DateTime _previousSample = DateTime.MinValue;
    private bool _hasCpuSample;
    private bool _hasNetworkSample;
    private string _cpuName = string.Empty;
    private string _osName = string.Empty;
    private string _osVersion = string.Empty;
    private bool _staticInfoLoaded;

    private readonly string _machineName = Environment.MachineName;
    private readonly string _userName = Environment.UserName;
    private readonly bool _elevated = NativeMethods.IsUserAnAdmin();
    private readonly string _version = typeof(SystemProbe).Assembly.GetName().Version?.ToString(3) ?? "0.5.0";

    public SystemSnapshot Sample()
    {
        lock (_gate)
        {
            LoadStaticInfo();

            var snapshot = new SystemSnapshot
            {
                HostName = _machineName,
                OsName = _osName,
                OsVersion = _osVersion,
                CpuName = _cpuName,
                UserName = _userName,
                IsElevated = _elevated,
                AgentVersion = _version,
                Timestamp = DateTimeOffset.Now,
                UptimeSeconds = Environment.TickCount64 / 1000.0,
            };

            var now = DateTime.UtcNow;
            var elapsed = _previousSample == DateTime.MinValue ? 0 : (now - _previousSample).TotalSeconds;

            if (NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
            {
                if (_hasCpuSample)
                {
                    var idleDelta = idle.Value - _previousIdle;
                    var total = (kernel.Value - _previousKernel) + (user.Value - _previousUser);
                    if (total > 0)
                    {
                        snapshot.CpuPercent = Math.Clamp(100.0 * (total - idleDelta) / total, 0, 100);
                    }
                }

                _previousIdle = idle.Value;
                _previousKernel = kernel.Value;
                _previousUser = user.Value;
                _hasCpuSample = true;
            }

            var memory = new NativeMethods.MemoryStatusEx
            {
                Length = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>(),
            };

            if (NativeMethods.GlobalMemoryStatusEx(ref memory))
            {
                snapshot.TotalMemoryBytes = memory.TotalPhys;
                snapshot.AvailableMemoryBytes = memory.AvailPhys;
                snapshot.MemoryPercent = memory.MemoryLoad;
            }

            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                    {
                        continue;
                    }

                    snapshot.Disks.Add(new DiskSnapshot
                    {
                        Name = drive.Name.TrimEnd('\\'),
                        TotalBytes = (ulong)drive.TotalSize,
                        FreeBytes = (ulong)drive.AvailableFreeSpace,
                    });
                }
            }
            catch
            {
                // Disks are optional telemetry.
            }

            try
            {
                long received = 0;
                long sent = 0;

                foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (network.OperationalStatus != OperationalStatus.Up ||
                        network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    try
                    {
                        var statistics = network.GetIPStatistics();
                        received += statistics.BytesReceived;
                        sent += statistics.BytesSent;
                    }
                    catch
                    {
                        // Adapter disappeared while sampling.
                    }

                }

                if (elapsed > 0 && _hasNetworkSample)
                {
                    snapshot.DownloadBytesPerSecond = Math.Max(0, (received - _previousReceived) / elapsed);
                    snapshot.UploadBytesPerSecond = Math.Max(0, (sent - _previousSent) / elapsed);
                }

                _previousReceived = received;
                _previousSent = sent;
                _hasNetworkSample = true;
            }
            catch
            {
                // Network statistics are optional telemetry.
            }

            if (NativeMethods.GetSystemPowerStatus(out var power))
            {
                snapshot.HasBattery = power.BatteryFlag != 128 && power.BatteryFlag != 255;
                snapshot.BatteryPercent = power.BatteryLifePercent <= 100 ? power.BatteryLifePercent : 0;
                snapshot.BatteryCharging = power.AclineStatus == 1;
            }

            foreach (var address in LocalAddresses())
            {
                snapshot.IpAddresses.Add(address.ToString());
            }

            _previousSample = now;
            return snapshot;
        }
    }

    public static IReadOnlyList<IPAddress> LocalAddresses()
    {
        var addresses = new List<IPAddress>();

        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up ||
                    network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var unicast in network.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                    {
                        addresses.Add(address);
                    }
                }
            }
        }
        catch
        {
            // Fall through to loopback.
        }

        if (addresses.Count == 0)
        {
            addresses.Add(IPAddress.Loopback);
        }

        return addresses;
    }

    private void LoadStaticInfo()
    {
        if (_staticInfoLoaded)
        {
            return;
        }

        _staticInfoLoaded = true;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            _osName = key?.GetValue("ProductName") as string ?? "Windows";
            var displayVersion = key?.GetValue("DisplayVersion") as string;
            var build = key?.GetValue("CurrentBuildNumber") as string;
            _osVersion = string.Join(
                " · ",
                new[] { displayVersion, build is null ? null : $"build {build}" }.Where(part => !string.IsNullOrWhiteSpace(part)));
        }
        catch
        {
            _osName = "Windows";
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            _cpuName = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? string.Empty;
        }
        catch
        {
            _cpuName = string.Empty;
        }
    }
}
