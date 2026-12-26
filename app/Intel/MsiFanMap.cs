namespace GHelper.Intel
{
    public interface IEc
    {
        bool Read(byte address, out byte value);
        bool Write(byte address, byte value);
    }

    // MSI EC fan table (register map as used by MControlCenter / msi-ec). No UI or config dependencies.
    public sealed class MsiFanMap
    {
        public const byte CpuTemps = 0x6A, CpuSpeeds = 0x72, GpuTemps = 0x82, GpuSpeeds = 0x8A;
        public const byte CpuTemp = 0x68, GpuTemp = 0x80, CpuTach = 0xCC, GpuTach = 0xCA;
        public const byte CoolerBoost = 0x98, CoolerBoostBit = 0x80;
        public const byte FanMode = 0xF4, ModeAuto = 0x0D, ModeAdvanced = 0x8D;
        public const byte Firmware = 0xA0;
        public const int FirmwareLength = 12, Temps = 6, Speeds = 7, TableLength = 13;
        public const string SupportedFirmware = "16U7EMS";

        private readonly IEc _ec;
        public MsiFanMap(IEc ec) => _ec = ec;

        public string ReadFirmware()
        {
            var chars = new System.Text.StringBuilder();
            for (int i = 0; i < FirmwareLength; i++)
            {
                if (!_ec.Read((byte)(Firmware + i), out byte b)) return "";
                if (b >= 0x20 && b < 0x7F) chars.Append((char)b);
            }
            return chars.ToString();
        }

        // 6 temperatures followed by 7 speeds
        public byte[]? ReadTable(bool gpu)
        {
            var table = new byte[TableLength];
            for (int i = 0; i < TableLength; i++)
                if (!_ec.Read(Address(gpu, i), out table[i])) return null;
            return table;
        }

        private static byte Address(bool gpu, int i) => (byte)(i < Temps
            ? (gpu ? GpuTemps : CpuTemps) + i
            : (gpu ? GpuSpeeds : CpuSpeeds) + i - Temps);

        // Anything else means the registers are not what we think they are: do not write.
        public static bool IsSane(byte[] t)
        {
            if (t.Length != TableLength) return false;
            for (int i = 0; i < Temps; i++)
                if (t[i] < 30 || t[i] > 100 || (i > 0 && t[i] <= t[i - 1])) return false;
            for (int i = Temps; i < TableLength; i++)
                if (t[i] > 150 || (i > Temps && t[i] < t[i - 1])) return false;
            return t[TableLength - 1] > 0;
        }

        private static int MinSpeed(int temp) => temp >= 90 ? 80 : temp >= 80 ? 60 : temp >= 70 ? 40 : 0;

        // M-Helper curve (8 temperatures + 8 percents) to MSI table, with a cooling floor.
        public static byte[] FromCurve(byte[] curve)
        {
            var t = new byte[TableLength];
            int temp = 39;
            for (int i = 0; i < Temps; i++)
            {
                temp = Math.Clamp(curve[i + 1], temp + 1, 85 + i); // last threshold never above 90
                t[i] = (byte)temp;
            }

            int speed = 0;
            for (int i = 0; i < Speeds; i++)
            {
                int wanted = i == Speeds - 1 ? Math.Max(curve[8 + 6], curve[8 + 7]) : curve[8 + i];
                int floor = i == 0 ? 0 : MinSpeed(t[i - 1]);
                speed = Math.Min(100, Math.Max(speed, Math.Max(wanted, floor)));
                t[Temps + i] = (byte)speed;
            }
            return t;
        }

        public static byte[] ToCurve(byte[] t)
        {
            var c = new byte[16];
            c[0] = (byte)Math.Max(20, t[0] - 10);
            c[8] = t[Temps];
            for (int i = 0; i < Temps; i++)
            {
                c[i + 1] = t[i];
                c[9 + i] = (byte)Math.Min(100, (int)t[Temps + i + 1]);
            }
            c[7] = (byte)Math.Min(100, t[Temps - 1] + 8);
            c[15] = c[14];
            return c;
        }

        private bool Put(byte address, byte value)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (_ec.Read(address, out byte now) && now == value) return true;
                _ec.Write(address, value);
            }
            return _ec.Read(address, out byte last) && last == value;
        }

        public bool WriteTable(bool gpu, byte[] table)
        {
            for (int i = 0; i < TableLength; i++)
                if (!Put(Address(gpu, i), table[i])) return false;
            return true;
        }

        public bool? ReadBoost() => _ec.Read(CoolerBoost, out byte v) ? (v & CoolerBoostBit) != 0 : null;

        // Other bits of the register are left as they are
        public bool SetBoost(bool on)
        {
            if (!_ec.Read(CoolerBoost, out byte v)) return false;
            return Put(CoolerBoost, (byte)(on ? v | CoolerBoostBit : v & ~CoolerBoostBit));
        }

        public bool SetMode(byte mode) => Put(FanMode, mode);
        public byte? ReadMode() => _ec.Read(FanMode, out byte m) ? m : null;
        public int? Read(byte address) => _ec.Read(address, out byte v) ? v : null;

        public int? Rpm(byte tach)
        {
            if (!_ec.Read(tach, out byte hi) || !_ec.Read((byte)(tach + 1), out byte lo)) return null;
            int raw = (hi << 8) | lo;
            return raw > 0 ? 480000 / raw : 0;
        }
    }
}
