using System;
using System.Runtime.InteropServices;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Seam for detecting whether the process runs with MSIX package identity (spec §6.1.1).
    /// </summary>
    public interface IPackageIdentityProbe
    {
        PackageProbeResult Probe();
    }

    /// <summary>
    /// Result of a package identity probe. <paramref name="Diagnostic"/> explains an unpackaged
    /// result that was not a plain "no package" answer (non-Windows, native error, missing API).
    /// </summary>
    public sealed record PackageProbeResult(bool IsPackaged, string? PackageFullName, string? Diagnostic);

    /// <summary>
    /// Asks <c>kernel32!GetCurrentPackageFullName</c> (P/Invoke, no WinRT) so the check is safe on
    /// every platform and in the Linux xUnit host (C5). Never throws.
    /// </summary>
    internal sealed class NativePackageIdentityProbe : IPackageIdentityProbe
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);

        public PackageProbeResult Probe() =>
            PackageIdentity.Evaluate(
                OperatingSystem.IsWindows(),
                OperatingSystem.IsWindowsVersionAtLeast(6, 2),
                NativeCall);

        private static (int rc, int length, string? name) NativeCall(int bufferLength)
        {
            var length = bufferLength;
            var buffer = bufferLength > 0 ? new char[bufferLength] : null;
            var rc = GetCurrentPackageFullName(ref length, buffer);
            var name = rc == PackageIdentity.ErrorSuccess && buffer != null ? new string(buffer) : null;
            return (rc, length, name);
        }
    }

    /// <summary>
    /// Package identity of the running process: packaged (MSIX, Store or sideloaded) or standalone.
    /// <see cref="Current"/> is computed once; <see cref="Interpret"/> is the pure, unit-tested core.
    /// </summary>
    public static class PackageIdentity
    {
        internal const int ErrorSuccess = 0, ErrorInsufficientBuffer = 122, AppModelErrorNoPackage = 15700;

        /// <summary>Largest package full name buffer accepted (chars, including the terminator).</summary>
        internal const int MaxBufferLength = 1024;

        internal const string NotWindowsDiagnostic = "not Windows";
        internal const string OldWindowsDiagnostic = "Windows version does not support package identity";

        private static readonly Lazy<PackageProbeResult> _current = new(() => SafeProbe(new NativePackageIdentityProbe()));

        /// <summary>
        /// The process's package identity; non-Windows → <c>(false, null, "not Windows")</c>. Never throws.
        /// </summary>
        public static PackageProbeResult Current => _current.Value;

        /// <summary>
        /// Runs <paramref name="probe"/>, turning any exception into an unpackaged result.
        /// </summary>
        internal static PackageProbeResult SafeProbe(IPackageIdentityProbe probe)
        {
            try
            {
                return probe?.Probe() ?? new PackageProbeResult(false, null, "no probe");
            }
            catch (Exception ex)
            {
                return new PackageProbeResult(false, null, ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Applies the platform guards, then <see cref="Interpret"/>.
        /// </summary>
        internal static PackageProbeResult Evaluate(bool isWindows, bool supportsPackageApi, Func<int, (int rc, int length, string? name)> call)
        {
            if (!isWindows)
            {
                return new PackageProbeResult(false, null, NotWindowsDiagnostic);
            }

            if (!supportsPackageApi)
            {
                return new PackageProbeResult(false, null, OldWindowsDiagnostic);
            }

            return Interpret(call);
        }

        /// <summary>
        /// Pure interpretation of the native call results. <paramref name="call"/> receives the buffer
        /// length to pass (0 = size query) and returns the return code, the required/written length
        /// and the name (when the call succeeded). Sequence: size query; 15700 → unpackaged;
        /// 122 → allocate (cap <see cref="MaxBufferLength"/>) and call again, retrying once if the
        /// name grew; 0 → packaged; anything else → unpackaged with <c>rc=&lt;n&gt;</c>. Never throws.
        /// </summary>
        internal static PackageProbeResult Interpret(Func<int, (int rc, int length, string? name)> call)
        {
            if (call == null)
            {
                return new PackageProbeResult(false, null, "no native call");
            }

            try
            {
                var (rc, length, name) = call(0);
                for (var attempt = 0; ; attempt++)
                {
                    switch (rc)
                    {
                        case AppModelErrorNoPackage:
                            return new PackageProbeResult(false, null, null);

                        case ErrorSuccess:
                            var fullName = name?.TrimEnd('\0');
                            return string.IsNullOrWhiteSpace(fullName)
                                ? new PackageProbeResult(false, null, "empty package name")
                                : new PackageProbeResult(true, fullName, null);

                        case ErrorInsufficientBuffer:
                            if (attempt >= 2)
                            {
                                return new PackageProbeResult(false, null, "package name length kept changing");
                            }

                            if (length <= 0 || length > MaxBufferLength)
                            {
                                return new PackageProbeResult(false, null, $"invalid package name length {length}");
                            }

                            (rc, length, name) = call(length);
                            continue;

                        default:
                            return new PackageProbeResult(false, null, $"rc={rc}");
                    }
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException)
            {
                return new PackageProbeResult(false, null, ex.GetType().Name);
            }
            catch (Exception ex)
            {
                return new PackageProbeResult(false, null, ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// One-line startup log text: "Edition: Microsoft Store (package &lt;PFN&gt;)" or
        /// "Edition: Standalone (data: &lt;kind&gt;)".
        /// </summary>
        public static string DescribeEdition(PackageProbeResult identity, AppDataRootKind dataRootKind)
        {
            return identity != null && identity.IsPackaged
                ? $"Edition: Microsoft Store (package {identity.PackageFullName})"
                : $"Edition: Standalone (data: {dataRootKind})";
        }
    }
}
