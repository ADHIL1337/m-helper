using System;
using System.Runtime.InteropServices;

namespace GHelper.Helpers
{
    public static class IntelPowerLimitControl
    {
        // MSR Addresses for Intel CPUs
        private const uint MSR_PL1 = 0x610;
        private const uint MSR_PL2 = 0x611;

        // Import WinRing0 DLL
        [DllImport("WinRing0x64.dll")]
        public static extern bool WriteMsr(uint index, ulong value);

        [DllImport("WinRing0x64.dll")]
        public static extern bool ReadMsr(uint index, out ulong value);

        // Power limit encoding (Watts to MSR format)
        private static ulong EncodePowerLimit(double watts)
        {
            // Intel: Power = value * 0.125
            // value = Power / 0.125
            uint encoded = (uint)(watts / 0.125);
            // Set enable bit (bit 15), lock bit (bit 63) if needed
            ulong result = encoded | (1UL << 15);
            return result;
        }

        public static bool SetPL1(double watts)
        {
            ulong value = EncodePowerLimit(watts);
            return WriteMsr(MSR_PL1, value);
        }

        public static bool SetPL2(double watts)
        {
            ulong value = EncodePowerLimit(watts);
            return WriteMsr(MSR_PL2, value);
        }

        // Optional: Read current PL1/PL2 values
        public static double GetPL1()
        {
            if (ReadMsr(MSR_PL1, out ulong value))
            {
                uint raw = (uint)(value & 0x7FFF); // only lower 15 bits
                return raw * 0.125;
            }
            return -1;
        }

        public static double GetPL2()
        {
            if (ReadMsr(MSR_PL2, out ulong value))
            {
                uint raw = (uint)(value & 0x7FFF);
                return raw * 0.125;
            }
            return -1;
        }
    }
}