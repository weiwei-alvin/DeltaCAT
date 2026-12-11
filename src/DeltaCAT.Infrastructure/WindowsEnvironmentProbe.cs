using System.Diagnostics;
using System.Runtime.InteropServices;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using Microsoft.Win32;

namespace DeltaCAT.Infrastructure;

public sealed class WindowsEnvironmentProbe : IEnvironmentProbe
{
    public EnvironmentSnapshot Probe()
    {
        bool isWindows = OperatingSystem.IsWindows();
        string osCaption = RuntimeInformation.OSDescription.Trim();
        string osVersion = Environment.OSVersion.Version.ToString();
        string osArch = RuntimeInformation.OSArchitecture.ToString();

        var (sdkOk, sdkVersion, sdkPath) = ProbeDotNetSdk();
        var (wordOk, wordPath, wordVersion) = isWindows ? ProbeWinWord() : (false, null, null);

        var reasons = new List<string>();
        if (!isWindows)
        {
            reasons.Add("Host OS is not Windows.");
        }
        if (!sdkOk)
        {
            reasons.Add(".NET SDK could not be detected.");
        }
        if (!wordOk)
        {
            reasons.Add("Microsoft Word (WINWORD.EXE) could not be found.");
        }

        return new EnvironmentSnapshot(
            Status: reasons.Count == 0 ? EnvironmentStatus.Ready : EnvironmentStatus.Blocked,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            IsWindows: isWindows,
            OsCaption: osCaption,
            OsVersion: osVersion,
            OsArchitecture: osArch,
            DotNetSdkAvailable: sdkOk,
            DotNetSdkVersion: sdkVersion,
            DotNetSdkPath: sdkPath,
            WordAvailable: wordOk,
            WordPath: wordPath,
            WordVersion: wordVersion,
            BlockingReasons: reasons);
    }

    private static (bool Available, string? Version, string? SdkPath) ProbeDotNetSdk()
    {
        try
        {
            string? version = RunDotNetCommand("--version");
            if (string.IsNullOrWhiteSpace(version))
            {
                return (false, null, null);
            }

            string? listSdks = RunDotNetCommand("--list-sdks");
            string? matchedPath = null;
            if (!string.IsNullOrWhiteSpace(listSdks))
            {
                foreach (string line in listSdks.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith(version, StringComparison.Ordinal))
                    {
                        int openBracket = line.IndexOf('[');
                        int closeBracket = line.LastIndexOf(']');
                        if (openBracket >= 0 && closeBracket > openBracket)
                        {
                            string basePath = line[(openBracket + 1)..closeBracket].Trim();
                            matchedPath = Path.Combine(basePath, version);
                            break;
                        }
                    }
                }
            }

            return (true, version, matchedPath);
        }
        catch
        {
            return (false, null, null);
        }
    }

    private static string? RunDotNetCommand(string arguments)
    {
        var psi = new ProcessStartInfo("dotnet", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return null;
        }

        string stdout = proc.StandardOutput.ReadToEnd().Trim();
        if (!proc.WaitForExit(5000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return null;
        }

        return proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout) ? stdout : null;
    }

    private static (bool Available, string? Path, string? Version) ProbeWinWord()
    {
        var candidates = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Winword.exe");
                if (key?.GetValue(null) is string regPath && !string.IsNullOrWhiteSpace(regPath))
                {
                    candidates.Add(regPath.Trim('"'));
                }
            }
            catch
            {
                // Fall back to standard installation paths.
            }
        }

        candidates.AddRange([
            @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE",
            @"C:\Program Files (x86)\Microsoft Office\root\Office16\WINWORD.EXE",
            @"C:\Program Files\Microsoft Office\Office16\WINWORD.EXE"
        ]);

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(candidate))
            {
                FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(candidate);
                string? ver = !string.IsNullOrWhiteSpace(fvi.ProductVersion)
                    ? fvi.ProductVersion
                    : fvi.FileVersion;
                if (!string.IsNullOrWhiteSpace(ver))
                {
                    return (true, candidate, ver);
                }
            }
        }

        return (false, null, null);
    }
}
