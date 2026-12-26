using GHelper.Helpers;
using System.Text;

namespace GHelper.Battery
{
    // Charge limit for MSI laptops, stored in the embedded controller.
    // Register layout follows the Linux msi-ec driver.
    public static class MsiBattery
    {
        private const byte ChargeControl = 0xEF;    // bit 7 set, bits 0-6 = stop charging at %
        private const byte FirmwareVersion = 0xA0;  // 12 ASCII characters
        private const int FirmwareLength = 12;

        // Only firmware families known to use this register (GL65 9SD / 9SDK generation)
        private static readonly string[] Supported = { "16U5EMS1", "16U7EMS1" };

        private static readonly object _lock = new();

        public static bool IsTarget => Intel.IntelCpu.IsTarget;

        public static bool SetLimit(int limit)
        {
            if (limit < 40 || limit > 100) return false;
            if (!ProcessHelper.IsUserAdministrator()) return false;

            lock (_lock)
            {
                try
                {
                    using var ec = new PawnIO.AcpiEc();
                    if (!ec.Initialize())
                    {
                        Logger.WriteLine("MSI battery: PawnIO or LpcACPIEC module unavailable");
                        return false;
                    }

                    string firmware = ReadFirmware(ec);
                    if (!Supported.Any(firmware.StartsWith))
                    {
                        Logger.WriteLine($"MSI battery: unsupported EC firmware '{firmware}', nothing written");
                        return false;
                    }

                    if (!ec.Read(ChargeControl, out byte before)) return false;

                    byte value = (byte)(0x80 | limit);
                    bool ok = ec.Write(ChargeControl, value)
                              && ec.Read(ChargeControl, out byte after)
                              && after == value;

                    Logger.WriteLine($"MSI battery [{firmware}] 0x{before:X2} -> 0x{value:X2} ({limit}%): {(ok ? "OK" : "failed")}");
                    return ok;
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("MSI battery: " + ex.Message);
                    return false;
                }
            }
        }

        private static string ReadFirmware(PawnIO.AcpiEc ec)
        {
            var text = new StringBuilder();
            for (int i = 0; i < FirmwareLength; i++)
            {
                if (!ec.Read((byte)(FirmwareVersion + i), out byte c)) return "";
                if (c == 0) break;
                text.Append((char)c);
            }
            return text.ToString();
        }
    }
}
