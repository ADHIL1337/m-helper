using HidSharp;
using System.Drawing;

namespace GHelper.Peripherals.Mouse
{
    // ATK / VXE NearLink mouse behind the "NK mouse NANO dongle" (373B:1216).
    // Protocol notes: https://github.com/cobanov/atkctl (MIT). Checked on a VXE R1 S.
    public class AtkMouse : IPeripheral
    {
        const int VendorId = 0x373B;
        const int ProductId = 0x1216;
        const int ReportLength = 64;

        const byte Receiver = 0, Mouse = 1;
        const byte CmdSetRate = 0x01, CmdSetStage = 0x02;
        const byte CmdSetSnapping = 0x0B, CmdSetRipple = 0x0C, CmdSetMotionSync = 0x0D, CmdSetSleep = 0x15, CmdSetDebounce = 0x16;
        public const int MinDpi = 50, MaxDpi = 12000;
        public static readonly int[] PollingRates = { 1000, 500, 250, 125 }; // index = rate code

        const byte CmdBattery = 0x07, CmdConfig = 0x09, CmdCharging = 0x0F, CmdMemory = 0x17, CmdLink = 0x81;

        public record Settings(int PollingRate, int DebounceMs, int SleepSeconds, bool MotionSync,
                               bool AngleSnapping, bool RippleControl, int[] DpiStages, Color[] DpiColors, int ActiveStage);

        private readonly HidDevice _device;
        private readonly object _lock = new();

        public bool IsDeviceReady { get; private set; }
        public int Battery { get; private set; }
        public bool Charging { get; private set; }

        private AtkMouse(HidDevice device) => _device = device;

        public static AtkMouse? Find()
        {
            foreach (var device in DeviceList.Local.GetHidDevices(VendorId, ProductId))
            {
                try
                {
                    if (device.GetMaxOutputReportLength() != ReportLength || device.GetMaxInputReportLength() != ReportLength) continue;
                    bool vendorPage = device.GetReportDescriptor().DeviceItems
                        .Any(item => item.Usages.GetAllValues().Any(usage => (usage >> 16) == 0xFF05));
                    if (vendorPage) return new AtkMouse(device);
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("ATK mouse detect: " + ex.Message);
                }
            }
            return null;
        }

        public string DevicePath => _device.DevicePath;

        public PeripheralType DeviceType() => PeripheralType.Mouse;
        public string GetDisplayName() => "VXE R1 S";
        public bool HasBattery() => true;
        public bool CanExport() => false;
        public byte[] Export() => Array.Empty<byte>();
        public bool Import(byte[] blob) => false;

        public void SynchronizeDevice() => ReadBattery();

        public void ReadBattery()
        {
            bool wasReady = IsDeviceReady;
            int oldBattery = Battery;
            bool oldCharging = Charging;

            // The receiver answers even when the mouse is off, so ask it first
            byte[]? link = Query(Receiver, CmdLink, new byte[1]);
            byte[]? battery = link?[7] == 1 ? Query(Mouse, CmdBattery, new byte[1]) : null;

            IsDeviceReady = battery is not null && battery[7] <= 100;
            if (IsDeviceReady)
            {
                Battery = battery![7];
                byte[]? charging = Query(Mouse, CmdCharging, new byte[1]);
                if (charging is not null) Charging = charging[7] == 1;
            }

            if (wasReady != IsDeviceReady || oldBattery != Battery || oldCharging != Charging)
                PeripheralsProvider.UpdatePeripheralsView();
        }

        public Settings? ReadSettings()
        {
            // The reply is cut to the request length, so requests are padded with zeros
            byte[]? config = Query(Mouse, CmdConfig, new byte[24]);
            if (config is null) return null;

            byte[]? table = ReadTable();
            if (table is null) return null;

            Logger.WriteLine("ATK config: " + BitConverter.ToString(config, 7, 14));
            Logger.WriteLine("ATK DPI table: " + BitConverter.ToString(table));

            // byte 0: active stage, byte 1: slot count, then 8 byte slots: x, y, colour
            var stages = new List<int>();
            var colours = new List<Color>();
            for (int slot = 0; slot < Math.Min((int)table[1], 8); slot++)
            {
                int dpi = table[2 + slot * 8] | table[3 + slot * 8] << 8;
                if (dpi == 0) break;
                stages.Add(dpi);
                int c = 6 + slot * 8; // blue, green, red
                colours.Add(Color.FromArgb(table[c + 2], table[c + 1], table[c]));
            }

            int[] rates = { 1000, 500, 250, 125, 8000, 4000, 2000 };
            int code = config[9];

            return new Settings(
                code < rates.Length ? rates[code] : 0,
                config[18],
                config[16] | config[17] << 8,
                config[13] != 0,
                config[14] != 0,
                config[15] != 0,
                stages.ToArray(),
                colours.ToArray(),
                table[0]);
        }

        // DPI table: 70 bytes from address 1, read in 10 byte blocks
        private byte[]? ReadTable()
        {
            byte[] table = new byte[70];
            for (int block = 0; block < 7; block++)
            {
                int address = 1 + block * 10;
                byte[] request = new byte[24];
                request[0] = (byte)address;
                request[2] = 10;
                byte[]? reply = Query(Mouse, CmdMemory, request);
                if (reply is null || reply[7] != address) return null;
                Array.Copy(reply, 10, table, block * 10, 10);
            }
            return table;
        }

        static int StageDpi(byte[] table, int stage) => table[2 + stage * 8] | table[3 + stage * 8] << 8;

        // Writes are always checked by reading the mouse back
        public bool SetActiveStage(int stage)
        {
            byte[]? table = ReadTable();
            if (table is null || stage < 0 || stage > 7 || StageDpi(table, stage) == 0) return false;

            WriteStage(table, stage, StageDpi(table, stage), table[4 + stage * 8] | table[5 + stage * 8] << 8, true);
            return ReadActiveStage() == stage;
        }

        public bool SetStageDpi(int stage, int dpi)
        {
            byte[]? table = ReadTable();
            if (table is null || stage < 0 || stage > 7 || StageDpi(table, stage) == 0) return false;
            if (dpi < MinDpi || dpi > MaxDpi) return false;

            Logger.WriteLine("ATK DPI table before write: " + BitConverter.ToString(table));
            WriteStage(table, stage, dpi, dpi, table[0] == stage);

            byte[]? after = ReadTable();
            return after is not null && StageDpi(after, stage) == dpi && after[0] == table[0];
        }

        // Slot: x, y, blue, green, red, alpha. Command: index, x, y, blue, green, red, 0, active
        private void WriteStage(byte[] table, int stage, int x, int y, bool active)
        {
            int colour = 6 + stage * 8;
            byte[] payload =
            {
                (byte)stage,
                (byte)x, (byte)(x >> 8),
                (byte)y, (byte)(y >> 8),
                table[colour], table[colour + 1], table[colour + 2],
                0,
                (byte)(active ? 1 : 0),
            };
            Query(Mouse, CmdSetStage, payload, 12);
            Thread.Sleep(100);
        }

        public bool SetStageColor(int stage, Color colour)
        {
            byte[]? table = ReadTable();
            if (table is null || stage < 0 || stage > 7 || StageDpi(table, stage) == 0) return false;

            int c = 6 + stage * 8;
            (table[c], table[c + 1], table[c + 2]) = (colour.B, colour.G, colour.R);
            WriteStage(table, stage, StageDpi(table, stage), table[4 + stage * 8] | table[5 + stage * 8] << 8, table[0] == stage);

            byte[]? after = ReadTable();
            return after is not null && after[c] == colour.B && after[c + 1] == colour.G && after[c + 2] == colour.R;
        }

        // Offsets are positions in the config reply
        public bool SetAngleSnapping(bool on) => SetOption(CmdSetSnapping, on ? 1 : 0, 14);
        public bool SetRippleControl(bool on) => SetOption(CmdSetRipple, on ? 1 : 0, 15);
        public bool SetMotionSync(bool on) => SetOption(CmdSetMotionSync, on ? 1 : 0, 13);
        public bool SetDebounce(int ms) => ms is >= 1 and <= 20 && SetOption(CmdSetDebounce, ms, 18);

        private bool SetOption(byte command, int value, int offset)
        {
            Query(Mouse, command, new[] { (byte)value }, 3);
            Thread.Sleep(150);

            byte[]? config = Query(Mouse, CmdConfig, new byte[24]);
            return config is not null && config[offset] == value;
        }

        public bool SetSleep(int seconds)
        {
            if (seconds < 30 || seconds > 1800) return false;

            Query(Mouse, CmdSetSleep, new[] { (byte)seconds, (byte)(seconds >> 8) }, 5);
            Thread.Sleep(150);

            byte[]? config = Query(Mouse, CmdConfig, new byte[24]);
            return config is not null && (config[16] | config[17] << 8) == seconds;
        }

        public bool SetPollingRate(int rate)
        {
            int code = Array.IndexOf(PollingRates, rate);
            if (code < 0) return false;

            Query(Mouse, CmdSetRate, new[] { (byte)code }, 3);
            Thread.Sleep(300);

            byte[]? config = Query(Mouse, CmdConfig, new byte[24]);
            return config is not null && config[9] == code;
        }

        // Only the first byte of the DPI table, cheap enough to poll
        public int? ReadActiveStage()
        {
            byte[] request = new byte[24];
            request[0] = 1;
            request[2] = 10;
            byte[]? reply = Query(Mouse, CmdMemory, request);
            return reply is not null && reply[7] == 1 ? reply[10] : null;
        }

        // Request and reply: report 8, checksum / 0x72, length, sequence, target, command, payload
        private byte[]? Query(byte target, byte command, byte[] payload, int paramLength = 0)
        {
            byte[] request = new byte[ReportLength];
            request[0] = 0x08;
            request[2] = 0x72;
            request[3] = (byte)(paramLength > 0 ? paramLength : payload.Length + 1); // writes pass their own
            request[5] = target;
            request[6] = command;
            request[7] = (byte)payload.Length;
            Array.Copy(payload, 0, request, 8, payload.Length);
            int sum = 0;
            for (int i = 2; i < ReportLength; i++) sum += request[i];
            request[1] = (byte)sum;

            lock (_lock)
            {
                try
                {
                    using var stream = _device.Open();
                    stream.ReadTimeout = 600;
                    stream.WriteTimeout = 600;

                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        stream.Write(request);
                        try
                        {
                            for (int i = 0; i < 8; i++)
                            {
                                byte[] reply = stream.Read();
                                if (reply.Length >= ReportLength && reply[1] == 0x72 && reply[5] == command)
                                    return reply[2] == 0xFF ? null : reply;
                            }
                        }
                        catch (TimeoutException) { }
                    }
                }
                catch (Exception ex)
                {
                    Logger.WriteLine($"ATK mouse command {command:X2}: {ex.Message}");
                }
            }
            return null;
        }
    }
}
