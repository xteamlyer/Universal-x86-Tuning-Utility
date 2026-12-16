using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Universal_x86_Tuning_Utility.Scripts.Misc
{
    /// <summary>
    /// Controls USB power-while-shutdown bit on compatible Tongfang / Mechrevo EC firmware
    /// via the ACPIDriver IOCTL transport (same register/mask as OpenRevo / TongfangUSBPowerControl).
    /// </summary>
    internal static class TongfangUsbPower
    {
        public const ushort EcRegister = 0x0767;
        public const byte UsbChargeMask = 0x10;

        private const string DevicePath = @"\\.\ACPIDriver";
        private const uint IoctlEcRead = 0x9C40A488;
        private const uint IoctlEcWrite = 0x9C40A48C;
        private const uint GenericReadWrite = 0xC0000000;
        private const uint OpenExisting = 3;
        private const uint FileShareReadWrite = 0x00000003;

        private static readonly object Gate = new();

        public readonly record struct Status(bool Enabled, byte RawValue, string Backend);

        public static bool IsAvailable()
        {
            try
            {
                using var handle = OpenDevice();
                return !handle.IsInvalid;
            }
            catch
            {
                return false;
            }
        }

        public static Status ReadStatus()
        {
            lock (Gate)
            {
                byte value = TransportRead(EcRegister);
                return new Status((value & UsbChargeMask) != 0, value, "ACPIDriver IOCTL");
            }
        }

        public static Status SetEnabled(bool enabled, bool strict = false)
        {
            lock (Gate)
            {
                byte current = TransportRead(EcRegister);
                byte updated = enabled
                    ? (byte)(current | UsbChargeMask)
                    : (byte)(current & ~UsbChargeMask);

                if (updated != current)
                    TransportWrite(EcRegister, updated);

                byte actual = TransportRead(EcRegister);
                bool result = (actual & UsbChargeMask) != 0;
                if (result != enabled)
                {
                    var message = $"EC verification failed: expected USB power {enabled}, got 0x{actual:X2}";
                    if (strict) throw new InvalidOperationException(message);
                    DiagnosticLogger.LogDebug(message);
                }

                return new Status(result, actual, "ACPIDriver IOCTL");
            }
        }

        public static bool TrySet(bool enabled, bool strict = false)
        {
            try
            {
                SetEnabled(enabled, strict);
                return true;
            }
            catch when (!strict)
            {
                return false;
            }
        }

        private static byte TransportRead(ushort register)
        {
            using var handle = OpenDevice();
            // Input: u32 register address. Output: u32 value (low byte is EC data).
            uint input = register;
            uint output = 0;
            if (!DeviceIoControl(handle, IoctlEcRead, ref input, 4, ref output, 4, out uint returned, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "EC read failed via ACPIDriver");
            if (returned < 4)
                throw new InvalidOperationException($"EC read returned only {returned} bytes");
            return (byte)(output & 0xFF);
        }

        private static void TransportWrite(ushort register, byte value)
        {
            using var handle = OpenDevice();
            // Input: [u32 address, u32 value]. Output: u32 (ignored).
            var input = new uint[] { register, value };
            uint output = 0;
            if (!DeviceIoControl(handle, IoctlEcWrite, input, 8, ref output, 4, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "EC write failed via ACPIDriver");
        }

        private static SafeFileHandle OpenDevice()
        {
            var handle = CreateFileW(
                DevicePath,
                GenericReadWrite,
                FileShareReadWrite,
                IntPtr.Zero,
                OpenExisting,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    $"Cannot open {DevicePath}. Run as Administrator and verify Tongfang/Mechrevo ACPIDriver is installed.");

            return handle;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            ref uint lpInBuffer,
            uint nInBufferSize,
            ref uint lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            uint[] lpInBuffer,
            uint nInBufferSize,
            ref uint lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);
    }
}
