namespace GHelper.Intel
{
    public interface IMsr
    {
        bool ReadMsr(uint msr, out ulong value);
        bool WriteMsr(uint msr, ulong value);
    }

    // Voltage offsets (OC mailbox, MSR 0x150) and package power limits (MSR 0x610).
    // No UI or config dependencies.
    public sealed class IntelTuning
    {
        public const uint MSR_OC_MAILBOX = 0x150;
        public const uint MSR_PLATFORM_INFO = 0x0CE;
        public const uint MSR_TEMPERATURE_TARGET = 0x1A2;
        public const int MinTemp = 75, MaxTemp = 100;
        private const ulong TempOffsetMask = 0x3FUL << 24;   // bits 29:24, degrees below TjMax
        public const uint MSR_RAPL_POWER_UNIT = 0x606;
        public const uint MSR_PKG_POWER_LIMIT = 0x610;

        public const int PlaneCore = 0, PlaneGpu = 1, PlaneCache = 2;
        public const int MinUV = -150, MinGpuUV = -80;
        public const int MinPL1 = 20, MaxPL1 = 65, MinPL2 = 30, MaxPL2 = 90;

        private const ulong PowerMask = 0x7FFFUL | (0x7FFFUL << 32);
        private const ulong EnableBits = (1UL << 15) | (1UL << 47);
        private const ulong LockBit = 1UL << 63;

        private readonly IMsr _msr;
        private ulong? _originalPower;

        public IntelTuning(IMsr msr) => _msr = msr;

        public static ulong EncodeOffset(int plane, int millivolts)
        {
            int units = (int)Math.Round(millivolts * 1.024);
            uint field = unchecked((uint)units << 21) & 0xFFE00000u;
            return 0x8000001100000000UL | ((ulong)plane << 40) | field;
        }

        public static int DecodeOffset(ulong raw)
        {
            int units = unchecked((int)(uint)raw) >> 21;   // signed, bits 31:21
            return (int)Math.Round(units / 1.024);
        }

        public int? ReadOffset(int plane)
        {
            ulong request = 0x8000001000000000UL | ((ulong)plane << 40);
            if (!_msr.WriteMsr(MSR_OC_MAILBOX, request)) return null;
            if (!_msr.ReadMsr(MSR_OC_MAILBOX, out ulong raw)) return null;
            if (((raw >> 32) & 0xFF) != 0) return null;    // mailbox error code
            return DecodeOffset(raw);
        }

        // True only if the CPU reports the new value back.
        public bool SetOffset(int plane, int millivolts)
        {
            millivolts = Math.Clamp(millivolts, plane == PlaneGpu ? MinGpuUV : MinUV, 0);
            if (!_msr.WriteMsr(MSR_OC_MAILBOX, EncodeOffset(plane, millivolts))) return false;
            int? actual = ReadOffset(plane);
            return actual.HasValue && Math.Abs(actual.Value - millivolts) <= 1;
        }

        private bool ReadPowerRaw(out ulong raw, out double wattsPerUnit)
        {
            raw = 0; wattsPerUnit = 0;
            if (!_msr.ReadMsr(MSR_RAPL_POWER_UNIT, out ulong unit)) return false;
            wattsPerUnit = 1.0 / (1 << (int)(unit & 0xF));
            return _msr.ReadMsr(MSR_PKG_POWER_LIMIT, out raw);
        }

        public (int pl1, int pl2, bool locked)? ReadPower()
        {
            if (!ReadPowerRaw(out ulong raw, out double w)) return null;
            return ((int)Math.Round((raw & 0x7FFF) * w),
                    (int)Math.Round(((raw >> 32) & 0x7FFF) * w),
                    (raw & LockBit) != 0);
        }

        public bool SetPower(int pl1, int pl2)
        {
            if (!ReadPowerRaw(out ulong raw, out double w) || (raw & LockBit) != 0) return false;
            _originalPower ??= raw;

            pl1 = Math.Clamp(pl1, MinPL1, MaxPL1);
            pl2 = Math.Clamp(pl2, Math.Max(MinPL2, pl1), MaxPL2);

            ulong value = (raw & ~PowerMask)
                        | ((ulong)Math.Round(pl1 / w) & 0x7FFF)
                        | (((ulong)Math.Round(pl2 / w) & 0x7FFF) << 32)
                        | EnableBits;

            if (!_msr.WriteMsr(MSR_PKG_POWER_LIMIT, value)) return false;
            var now = ReadPower();
            return now.HasValue && now.Value.pl1 == pl1 && now.Value.pl2 == pl2;
        }

        public (int pl1, int pl2)? OriginalPower()
        {
            if (!_originalPower.HasValue || !_msr.ReadMsr(MSR_RAPL_POWER_UNIT, out ulong unit)) return null;
            double w = 1.0 / (1 << (int)(unit & 0xF));
            ulong raw = _originalPower.Value;
            return ((int)Math.Round((raw & 0x7FFF) * w), (int)Math.Round(((raw >> 32) & 0x7FFF) * w));
        }

        public bool RestorePower()
            => !_originalPower.HasValue || _msr.WriteMsr(MSR_PKG_POWER_LIMIT, _originalPower.Value);

        // TjMax and how far below it the CPU starts to throttle
        public (int tjMax, int offset)? ReadTemp()
        {
            if (!_msr.ReadMsr(MSR_TEMPERATURE_TARGET, out ulong raw)) return null;
            int tjMax = (int)((raw >> 16) & 0xFF);
            if (tjMax < 85 || tjMax > 115) return null;    // not a believable reading
            return (tjMax, (int)((raw & TempOffsetMask) >> 24));
        }

        // Changes only the offset bits. True only if the CPU reports the new value back.
        public bool SetTempOffset(int offset)
        {
            if (offset < 0 || offset > 0x3F) return false;
            if (!_msr.ReadMsr(MSR_PLATFORM_INFO, out ulong info) || (info & (1UL << 30)) == 0) return false;
            if (!_msr.ReadMsr(MSR_TEMPERATURE_TARGET, out ulong raw)) return false;
            ulong value = (raw & ~TempOffsetMask) | ((ulong)offset << 24);
            if (!_msr.WriteMsr(MSR_TEMPERATURE_TARGET, value)) return false;
            return ReadTemp()?.offset == offset;
        }

        // Zero offsets and restore the power limits seen before the first change.
        public bool Reset()
        {
            bool ok = SetOffset(PlaneCore, 0) & SetOffset(PlaneCache, 0) & SetOffset(PlaneGpu, 0);
            if (_originalPower.HasValue) ok &= _msr.WriteMsr(MSR_PKG_POWER_LIMIT, _originalPower.Value);
            return ok;
        }
    }
}
