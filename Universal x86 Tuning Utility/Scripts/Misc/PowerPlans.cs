using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Universal_x86_Tuning_Utility.Scripts.Misc
{
    internal class PowerPlans
    {
        public readonly record struct PowerScheme(string Guid, string Name, bool IsActive);

        // Well-known aliases accepted by powercfg
        public const string SchemeMax = "SCHEME_MAX";       // High performance
        public const string SchemeBalanced = "SCHEME_BALANCED";
        public const string SchemeMin = "SCHEME_MIN";       // Power saver

        public static List<PowerScheme> ListSchemes()
        {
            var schemes = new List<PowerScheme>();
            try
            {
                var output = RunPowerCfgCapture("/list");
                // Lines like: Power Scheme GUID: xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx  (Name) *
                var regex = new Regex(
                    @"Power Scheme GUID:\s*([0-9a-fA-F\-]{36})\s+\((.+?)\)(\s+\*)?",
                    RegexOptions.Compiled);

                foreach (Match match in regex.Matches(output))
                {
                    schemes.Add(new PowerScheme(
                        match.Groups[1].Value,
                        match.Groups[2].Value.Trim(),
                        match.Groups[3].Success));
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.LogError(ex, "Failed to list Windows power schemes");
            }

            return schemes;
        }

        public static string? GetActiveSchemeGuid()
        {
            try
            {
                var output = RunPowerCfgCapture("/getactivescheme");
                var match = Regex.Match(output, @"GUID:\s*([0-9a-fA-F\-]{36})", RegexOptions.IgnoreCase);
                return match.Success ? match.Groups[1].Value : null;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.LogError(ex, "Failed to get active Windows power scheme");
                return null;
            }
        }

        /// <summary>
        /// Activate a power scheme by GUID or well-known alias (SCHEME_BALANCED, SCHEME_MAX, SCHEME_MIN).
        /// </summary>
        public static void SetActiveScheme(string scheme, bool strict = false)
        {
            if (string.IsNullOrWhiteSpace(scheme))
                return;

            RunPowerCfg(strict, "/setactive", scheme.Trim());
        }

        public static async Task SetActiveSchemeAsync(string scheme)
        {
            await Task.Run(() => SetActiveScheme(scheme, strict: false));
        }

        public async static void HideAttribute(string subGroup, string attribute)
        {
            await Task.Run(() =>
            {
                RunPowerCfg(false, "-attributes", subGroup, attribute, "-ATTRIB_HIDE");
            });
        }

        public async static void SetPowerValue(string scheme, string subGroup, string powerSetting, uint value, bool isAC)
        {
            await Task.Run(() =>
            {
                RunPowerCfg(false,
                    $"/set{(isAC ? "ac" : "dc")}valueindex",
                    scheme, subGroup, powerSetting, value.ToString());
            });
        }

        private static string RunPowerCfgCapture(params string[] arguments)
        {
            var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };

            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Failed to start powercfg.exe");

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);
            return output;
        }

        private static void RunPowerCfg(bool strict, params string[] arguments)
        {
            try
            {
                var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                };

                foreach (var argument in arguments)
                    startInfo.ArgumentList.Add(argument);

                using var process = Process.Start(startInfo);
                if (process == null)
                    return;

                if (!process.WaitForExit(5000) && strict)
                    throw new TimeoutException("Windows did not confirm the power configuration change.");

                if (process.HasExited && process.ExitCode != 0)
                {
                    var error = $"powercfg exited with code {process.ExitCode}: {process.StandardError.ReadToEnd()}";
                    if (strict) throw new InvalidOperationException(error.Trim());
                    DiagnosticLogger.LogDebug(error);
                }
            }
            catch (Exception ex)
            {
                if (strict) throw;
                DiagnosticLogger.LogError(ex, "Failed to apply Windows power scheme");
            }
        }
    }
}
