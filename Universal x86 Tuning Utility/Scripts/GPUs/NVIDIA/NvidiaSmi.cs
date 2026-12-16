using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Universal_x86_Tuning_Utility.Scripts.Misc;

namespace Universal_x86_Tuning_Utility.Scripts.GPUs.NVIDIA
{
    /// <summary>
    /// Thin wrapper around nvidia-smi for clock locks and power limit.
    /// Prefer the first nvidia-smi found on PATH or under Program Files\NVIDIA Corporation\NVSMI.
    /// </summary>
    internal static class NvidiaSmi
    {
        private static string? _resolvedPath;
        private static bool _lookedUp;

        public static bool IsAvailable()
        {
            return !string.IsNullOrEmpty(ResolvePath());
        }

        public static string? ResolvePath()
        {
            if (_lookedUp)
                return _resolvedPath;

            _lookedUp = true;

            try
            {
                var fromPath = FindOnPath("nvidia-smi.exe") ?? FindOnPath("nvidia-smi");
                if (fromPath != null)
                {
                    _resolvedPath = fromPath;
                    return _resolvedPath;
                }

                var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                var candidates = new[]
                {
                    Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
                };

                foreach (var candidate in candidates)
                {
                    if (File.Exists(candidate))
                    {
                        _resolvedPath = candidate;
                        return _resolvedPath;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.LogError(ex, "Failed to locate nvidia-smi");
            }

            return null;
        }

        /// <summary>
        /// Lock GPU clocks. Single value locks to that clock; pair min,max locks a range.
        /// Optional mode: 0 or 1 (nvidia-smi --mode).
        /// </summary>
        public static bool LockGpuClocks(int minMhz, int? maxMhz = null, int? mode = null, bool strict = false)
        {
            if (minMhz <= 0)
                return false;

            var clocks = maxMhz is null || maxMhz == minMhz
                ? minMhz.ToString()
                : $"{minMhz},{maxMhz.Value}";

            var args = $"-lgc {clocks}";
            if (mode is >= 0)
                args += $" -m {mode.Value}";

            return Run(args, strict);
        }

        public static bool LockMemoryClocks(int minMhz, int? maxMhz = null, bool strict = false)
        {
            if (minMhz <= 0)
                return false;

            var clocks = maxMhz is null || maxMhz == minMhz
                ? minMhz.ToString()
                : $"{minMhz},{maxMhz.Value}";

            return Run($"-lmc {clocks}", strict);
        }

        public static bool ResetGpuClocks(bool strict = false) => Run("-rgc", strict);

        public static bool ResetMemoryClocks(bool strict = false) => Run("-rmc", strict);

        public static bool ResetClocks(bool strict = false)
        {
            var okGpu = ResetGpuClocks(strict);
            var okMem = ResetMemoryClocks(strict);
            return okGpu && okMem;
        }

        public static bool SetPowerLimit(int watts, bool strict = false)
        {
            if (watts <= 0)
                return false;
            return Run($"-pl {watts}", strict);
        }

        /// <summary>
        /// Apply a compact preset command value.
        /// Formats:
        ///   LGC=min[,max][;mode=N]
        ///   LMC=min[,max]
        ///   PL=watts
        ///   RGC
        ///   RMC
        ///   RESET
        /// Multiple segments can be joined with '|'.
        /// </summary>
        public static bool ApplyCommand(string value, bool strict = false)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var ok = true;
            foreach (var segment in value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (segment.Equals("RESET", StringComparison.OrdinalIgnoreCase)
                    || segment.Equals("RGC,RMC", StringComparison.OrdinalIgnoreCase))
                {
                    ok &= ResetClocks(strict);
                    continue;
                }

                if (segment.Equals("RGC", StringComparison.OrdinalIgnoreCase))
                {
                    ok &= ResetGpuClocks(strict);
                    continue;
                }

                if (segment.Equals("RMC", StringComparison.OrdinalIgnoreCase))
                {
                    ok &= ResetMemoryClocks(strict);
                    continue;
                }

                if (segment.StartsWith("LGC=", StringComparison.OrdinalIgnoreCase))
                {
                    ok &= ParseAndLockGpu(segment[4..], strict);
                    continue;
                }

                if (segment.StartsWith("LMC=", StringComparison.OrdinalIgnoreCase))
                {
                    ok &= ParseAndLockMem(segment[4..], strict);
                    continue;
                }

                if (segment.StartsWith("PL=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(segment[3..].Trim(), out var watts))
                        ok &= SetPowerLimit(watts, strict);
                    else if (strict)
                        throw new ArgumentException($"Invalid nvidia-smi power limit: {segment}");
                    else
                        ok = false;
                    continue;
                }

                if (strict)
                    throw new ArgumentException($"Unknown nvidia-smi command segment: {segment}");
                ok = false;
            }

            return ok;
        }

        private static bool ParseAndLockGpu(string body, bool strict)
        {
            // body: "2700" | "500,500" | "2700;mode=1" | "500,2700;mode=0"
            int? mode = null;
            var clockPart = body;
            var modeIdx = body.IndexOf(";mode=", StringComparison.OrdinalIgnoreCase);
            if (modeIdx >= 0)
            {
                clockPart = body[..modeIdx];
                if (int.TryParse(body[(modeIdx + 6)..].Trim(), out var m))
                    mode = m;
            }

            if (!TryParseClockPair(clockPart, out var min, out var max))
            {
                if (strict) throw new ArgumentException($"Invalid LGC value: {body}");
                return false;
            }

            return LockGpuClocks(min, max, mode, strict);
        }

        private static bool ParseAndLockMem(string body, bool strict)
        {
            if (!TryParseClockPair(body, out var min, out var max))
            {
                if (strict) throw new ArgumentException($"Invalid LMC value: {body}");
                return false;
            }

            return LockMemoryClocks(min, max, strict);
        }

        private static bool TryParseClockPair(string text, out int min, out int? max)
        {
            min = 0;
            max = null;
            text = text.Trim();
            if (string.IsNullOrEmpty(text))
                return false;

            var parts = text.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 1)
            {
                if (!int.TryParse(parts[0], out min) || min <= 0)
                    return false;
                return true;
            }

            if (parts.Length == 2
                && int.TryParse(parts[0], out min)
                && int.TryParse(parts[1], out var maxVal)
                && min > 0
                && maxVal > 0)
            {
                max = maxVal;
                return true;
            }

            return false;
        }

        private static bool Run(string arguments, bool strict)
        {
            var path = ResolvePath();
            if (path == null)
            {
                var message = "nvidia-smi.exe was not found on PATH or under NVIDIA Corporation\\NVSMI.";
                if (strict) throw new FileNotFoundException(message);
                DiagnosticLogger.LogDebug(message);
                return false;
            }

            try
            {
                var startInfo = new ProcessStartInfo(path)
                {
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    if (strict) throw new InvalidOperationException("Failed to start nvidia-smi.");
                    return false;
                }

                var stdout = process.StandardOutput.ReadToEnd();
                var stderr = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(15000))
                {
                    try { process.Kill(true); } catch { /* ignore */ }
                    if (strict) throw new TimeoutException("nvidia-smi timed out.");
                    return false;
                }

                if (process.ExitCode != 0)
                {
                    var error = $"nvidia-smi {arguments} exited with {process.ExitCode}: {stderr}{stdout}".Trim();
                    if (strict) throw new InvalidOperationException(error);
                    DiagnosticLogger.LogDebug(error);
                    return false;
                }

                return true;
            }
            catch (Exception ex) when (!strict)
            {
                DiagnosticLogger.LogError(ex, $"nvidia-smi failed: {arguments}");
                return false;
            }
        }

        private static string? FindOnPath(string fileName)
        {
            var pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathEnv))
                return null;

            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var full = Path.Combine(dir.Trim('"'), fileName);
                    if (File.Exists(full))
                        return full;
                }
                catch
                {
                    // ignore bad PATH entries
                }
            }

            return null;
        }
    }
}
