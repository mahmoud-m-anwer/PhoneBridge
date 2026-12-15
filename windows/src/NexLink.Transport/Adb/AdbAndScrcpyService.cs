using System.Diagnostics;
using System.Text;
using NexLink.Core.Models;
using NexLink.Core.Protocol;

namespace NexLink.Transport.Adb;

public sealed class AdbAndScrcpyService : IAsyncDisposable
{
    private Process? _scrcpyProcess;
    private string? _customToolsDir;
    private bool _isRecording;
    private string? _recordingOutputPath;

    public event EventHandler<MirroringSessionStatus>? StatusChanged;

    public void SetCustomToolsDirectory(string? directory)
    {
        _customToolsDir = directory;
    }

    public MirroringSessionStatus GetCurrentStatus()
    {
        string? adbPath = ResolveExecutable("adb.exe");
        string? scrcpyPath = ResolveExecutable("scrcpy.exe");
        bool running = _scrcpyProcess is { HasExited: false };

        string diag = (adbPath is not null, scrcpyPath is not null) switch
        {
            (true, true) => "ADB & scrcpy ready. Ensure Developer Options -> USB Debugging (or Wireless Debugging) is authorized on your Android device.",
            (true, false) => "ADB is installed (USB tunnel & screenshots ready). Install or point NEXLINK to portable scrcpy.exe to enable interactive real-time video mirroring.",
            (false, _) => "Neither adb.exe nor scrcpy.exe found. Place portable scrcpy (which includes adb.exe) in Settings -> Screen Mirroring Tools Folder."
        };

        return new MirroringSessionStatus
        {
            IsRunning = running,
            AdbAvailable = adbPath is not null,
            ScrcpyAvailable = scrcpyPath is not null,
            AdbExecutablePath = adbPath,
            ScrcpyExecutablePath = scrcpyPath,
            IsRecording = running && _isRecording,
            ActiveRecordingPath = running ? _recordingOutputPath : null,
            StatusMessage = running ? "Mirroring Active" : "Standby",
            DiagnosticMessage = diag
        };
    }

    public async Task<MirroringSessionStatus> ProbeAdbDevicesAsync(CancellationToken ct = default)
    {
        var status = GetCurrentStatus();
        if (status.AdbExecutablePath is null)
            return status;

        var (exitCode, stdout, _) = await RunProcessCaptureAsync(status.AdbExecutablePath, "devices -l", ct);
        if (exitCode == 0)
        {
            foreach (string rawLine in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) || line.StartsWith('*'))
                    continue;

                string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;

                string serial = parts[0];
                string state = parts[1];
                if (state.Equals("device", StringComparison.OrdinalIgnoreCase))
                    status.AuthorizedDevices.Add(serial);
                else if (state.Equals("unauthorized", StringComparison.OrdinalIgnoreCase))
                    status.UnauthorizedDevices.Add(serial);
            }
        }

        if (status.UnauthorizedDevices.Count > 0)
        {
            status.DiagnosticMessage = "Phone detected via ADB, but authorization is pending! Unlock your phone and tap 'Allow USB debugging' on the RSA key prompt.";
        }
        else if (status.AuthorizedDevices.Count > 0 && !status.IsRunning)
        {
            status.StatusMessage = $"Authorized ({status.AuthorizedDevices[0]})";
        }

        StatusChanged?.Invoke(this, status);
        return status;
    }

    public async Task<(bool Success, string Message)> EnableUsbNexLinkTunnelAsync(string? serial = null, CancellationToken ct = default)
    {
        string? adb = ResolveExecutable("adb.exe");
        if (adb is null)
            return (false, "adb.exe not found on system.");

        string prefix = string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";
        var r1 = await RunProcessCaptureAsync(adb, $"{prefix}forward tcp:{ProtocolConstants.ControlTlsPort} tcp:{ProtocolConstants.ControlTlsPort}", ct);
        var r2 = await RunProcessCaptureAsync(adb, $"{prefix}forward tcp:{ProtocolConstants.TransferTlsPort} tcp:{ProtocolConstants.TransferTlsPort}", ct);

        if (r1.ExitCode == 0 && r2.ExitCode == 0)
        {
            return (true, $"USB high-speed encrypted tunnel established on localhost:{ProtocolConstants.ControlTlsPort}.");
        }

        return (false, string.IsNullOrWhiteSpace(r1.Stderr) ? "Failed to establish ADB USB port forward. Verify USB debugging is authorized." : r1.Stderr.Trim());
    }

    public async Task<(bool Success, string Message)> PairWirelessDebuggingAsync(string ipAndPairingPort, string sixDigitCode, CancellationToken ct = default)
    {
        string? adb = ResolveExecutable("adb.exe");
        if (adb is null)
            return (false, "adb.exe is required for Android 11+ Wireless Debugging pairing.");

        if (string.IsNullOrWhiteSpace(ipAndPairingPort) || string.IsNullOrWhiteSpace(sixDigitCode))
            return (false, "Enter both the Wireless Debugging IP:Port and the 6-digit pairing code shown in Developer Options.");

        var (exitCode, stdout, stderr) = await RunProcessCaptureAsync(adb, $"pair {ipAndPairingPort.Trim()} {sixDigitCode.Trim()}", ct);
        string combined = $"{stdout}\n{stderr}".Trim();
        bool ok = exitCode == 0 && combined.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase);
        return (ok, string.IsNullOrWhiteSpace(combined) ? (ok ? "Paired wireless debugging." : "Pairing failed.") : combined);
    }

    public async Task<(bool Success, string Message)> ConnectWirelessAdbAsync(string ipAndConnectPort, CancellationToken ct = default)
    {
        string? adb = ResolveExecutable("adb.exe");
        if (adb is null)
            return (false, "adb.exe is required for Wireless ADB connection.");

        var (exitCode, stdout, stderr) = await RunProcessCaptureAsync(adb, $"connect {ipAndConnectPort.Trim()}", ct);
        string combined = $"{stdout}\n{stderr}".Trim();
        bool ok = exitCode == 0 && combined.Contains("connected to", StringComparison.OrdinalIgnoreCase) &&
                  !combined.Contains("cannot connect", StringComparison.OrdinalIgnoreCase);
        await ProbeAdbDevicesAsync(ct);
        return (ok, combined);
    }

    public async Task<(bool Success, string Message)> StartScreenMirroringAsync(
        MirroringConfig config,
        string? targetSerial = null,
        string? recordToFilePath = null,
        CancellationToken ct = default)
    {
        if (_scrcpyProcess is { HasExited: false })
            return (true, "Screen mirroring session is already active.");

        if (!string.IsNullOrWhiteSpace(config.CustomScrcpyDirectory))
            _customToolsDir = config.CustomScrcpyDirectory;

        var probe = await ProbeAdbDevicesAsync(ct);
        if (probe.ScrcpyExecutablePath is null)
        {
            return (false, "scrcpy.exe was not found. Configure your scrcpy folder path in Mirroring Settings first.");
        }

        if (probe.AuthorizedDevices.Count == 0)
        {
            if (probe.UnauthorizedDevices.Count > 0)
                return (false, "Phone is connected but USB/Wireless debugging is not yet authorized on your phone screen.");
            return (false, "No authorized Android debugging device detected. Enable Developer Options -> USB Debugging or Wireless Debugging first.");
        }

        string serial = targetSerial ?? probe.AuthorizedDevices[0];
        var args = new List<string>
        {
            $"-s \"{serial}\"",
            $"--window-title \"NEXLINK Mirror - {serial}\"",
            $"--max-size={Math.Clamp(config.MaxResolution, 640, 3840)}",
            $"--video-bit-rate={Math.Clamp(config.BitrateMbps, 1, 64)}M",
            $"--max-fps={Math.Clamp(config.MaxFps, 15, 120)}"
        };

        if (config.StartFullscreen) args.Add("--fullscreen");
        if (config.StayAwake) args.Add("--stay-awake");
        if (config.TurnPhoneScreenOff) args.Add("--turn-screen-off");
        if (!config.EnableAudio) args.Add("--no-audio");

        _isRecording = !string.IsNullOrWhiteSpace(recordToFilePath);
        _recordingOutputPath = recordToFilePath;
        if (_isRecording && recordToFilePath is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(recordToFilePath)!);
            args.Add($"--record=\"{recordToFilePath}\"");
        }

        var psi = new ProcessStartInfo
        {
            FileName = probe.ScrcpyExecutablePath,
            Arguments = string.Join(' ', args),
            WorkingDirectory = Path.GetDirectoryName(probe.ScrcpyExecutablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };

        _scrcpyProcess = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _scrcpyProcess.Exited += (_, _) =>
        {
            _isRecording = false;
            StatusChanged?.Invoke(this, GetCurrentStatus());
        };

        _scrcpyProcess.Start();
        StatusChanged?.Invoke(this, GetCurrentStatus());
        return (true, _isRecording
            ? $"Mirroring & recording started ({Path.GetFileName(recordToFilePath)})."
            : $"Real-time screen mirroring started on {serial}.");
    }

    public void StopScreenMirroring()
    {
        if (_scrcpyProcess is { HasExited: false })
        {
            try { _scrcpyProcess.Kill(entireProcessTree: true); } catch { }
        }
        _scrcpyProcess?.Dispose();
        _scrcpyProcess = null;
        _isRecording = false;
        StatusChanged?.Invoke(this, GetCurrentStatus());
    }

    public async Task<(bool Success, string SavedFilePath, string Message)> CapturePhoneScreenshotAsync(
        string outputDirectory,
        string? serial = null,
        CancellationToken ct = default)
    {
        string? adb = ResolveExecutable("adb.exe");
        if (adb is null)
            return (false, "", "adb.exe is required to capture direct lossless ADB screenshots.");

        var probe = await ProbeAdbDevicesAsync(ct);
        if (probe.AuthorizedDevices.Count == 0)
            return (false, "", "No authorized ADB device connected for screenshot capture.");

        string activeSerial = serial ?? probe.AuthorizedDevices[0];
        Directory.CreateDirectory(outputDirectory);
        string filePath = Path.Combine(outputDirectory, $"NEXLINK_Screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png");

        var psi = new ProcessStartInfo
        {
            FileName = adb,
            Arguments = $"-s \"{activeSerial}\" exec-out screencap -p",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi);
        if (proc is null)
            return (false, "", "Failed to invoke adb screencap.");

        await using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
        {
            await proc.StandardOutput.BaseStream.CopyToAsync(fs, ct);
        }
        await proc.WaitForExitAsync(ct);

        if (proc.ExitCode != 0 || new FileInfo(filePath).Length < 128)
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            string err = await proc.StandardError.ReadToEndAsync(ct);
            return (false, "", string.IsNullOrWhiteSpace(err) ? "Screenshot capture failed (screen may be DRM-protected)." : err.Trim());
        }

        return (true, filePath, $"Screenshot saved to {filePath}");
    }

    private string? ResolveExecutable(string exeName)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_customToolsDir))
            candidates.Add(Path.Combine(_customToolsDir, exeName));

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools", "scrcpy", exeName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools", exeName));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "platform-tools", exeName));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", exeName));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexLinkBuildTools", "scrcpy", exeName));

        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                }
            }
        }

        return null;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessCaptureAsync(
        string fileName,
        string arguments,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {fileName}");
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }

    public ValueTask DisposeAsync()
    {
        StopScreenMirroring();
        return ValueTask.CompletedTask;
    }
}
