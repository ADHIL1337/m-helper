using GHelper.Helpers;

namespace GHelper.Intel
{
    // Connects the stock fan charts to the MSI embedded controller.
    public static class MsiFans
    {
        private static MsiFanMap? _map;
        private static bool _checked;
        private static readonly object _lock = new();

        // Stock tables + fan mode, saved before the very first write
        private static readonly string Backup = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MHelper", "msi_fan_stock.bin");

        public static string Status { get; private set; } = "Run as administrator with PawnIO to control MSI fans";

        private static MsiFanMap? Get()
        {
            if (_checked || !ProcessHelper.IsUserAdministrator()) return _map;
            _checked = true;
            try
            {
                var ec = new PawnIO.AcpiEc();
                if (!ec.Initialize())
                {
                    Status = "PawnIO driver not available";
                    ec.Dispose();
                    _checked = false;
                    return null;
                }

                var map = new MsiFanMap(ec);
                string firmware = map.ReadFirmware();
                var cpu = map.ReadTable(false);
                var gpu = map.ReadTable(true);
                Logger.WriteLine($"MSI EC {firmware} mode {map.ReadMode():X2} CPU {Hex(cpu)} GPU {Hex(gpu)}");

                if (!firmware.StartsWith(MsiFanMap.SupportedFirmware))
                    Status = $"Fan control off: untested EC firmware '{firmware}'";
                else if (cpu == null || gpu == null || (!File.Exists(Backup) && (!MsiFanMap.IsSane(cpu) || !MsiFanMap.IsSane(gpu))))
                    Status = "Fan control off: EC fan table looks unexpected, see log";
                else
                {
                    if (!File.Exists(Backup))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(Backup)!);
                        byte mode = map.ReadMode() ?? MsiFanMap.ModeAuto;
                        if (mode == MsiFanMap.ModeAdvanced) mode = MsiFanMap.ModeAuto;
                        File.WriteAllBytes(Backup, cpu.Concat(gpu).Append(mode).ToArray());
                    }
                    _map = map;
                    Status = "";
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine("MSI EC: " + ex.Message);
                Status = "MSI fan control error, see log";
            }
            return _map;
        }

        private static string Hex(byte[]? data) => data == null ? "?" : BitConverter.ToString(data);

        private static byte[]? ReadBackup()
        {
            if (!File.Exists(Backup)) return null;
            var data = File.ReadAllBytes(Backup);
            return data.Length == MsiFanMap.TableLength * 2 + 1 ? data : null;
        }

        // Stock curve in M-Helper format, or null if the EC could not be read
        public static byte[]? DefaultCurve(bool gpu)
        {
            lock (_lock)
            {
                Get();
                var data = ReadBackup();
                if (data == null) return null;
                return MsiFanMap.ToCurve(data.Skip(gpu ? MsiFanMap.TableLength : 0).Take(MsiFanMap.TableLength).ToArray());
            }
        }

        public static bool Apply(byte[] cpuCurve, byte[] gpuCurve)
        {
            lock (_lock)
            {
                var map = Get();
                if (map == null || cpuCurve.Length != 16 || gpuCurve.Length != 16) return false;

                bool ok = map.WriteTable(false, MsiFanMap.FromCurve(cpuCurve))
                        && map.WriteTable(true, MsiFanMap.FromCurve(gpuCurve))
                        && map.SetMode(MsiFanMap.ModeAdvanced);

                if (!ok)
                {
                    Logger.WriteLine("MSI fans: write failed, restoring stock");
                    RestoreStock(map);
                    Status = "Fan curve write failed, stock curve restored";
                }
                else
                {
                    Status = "";
                    Logger.WriteLine($"MSI fans applied: CPU {Hex(map.ReadTable(false))} GPU {Hex(map.ReadTable(true))} " +
                                     $"| {map.Read(MsiFanMap.CpuTemp)}C {map.Rpm(MsiFanMap.CpuTach)}RPM, {map.Read(MsiFanMap.GpuTemp)}C {map.Rpm(MsiFanMap.GpuTach)}RPM");
                }
                return ok;
            }
        }

        // Null when not admin or the EC is unavailable
        public static int? GetRpm(bool gpu)
        {
            lock (_lock) return Get()?.Rpm(gpu ? MsiFanMap.GpuTach : MsiFanMap.CpuTach);
        }

        public static bool? GetBoost()
        {
            lock (_lock) return Get()?.ReadBoost();
        }

        public static bool SetBoost(bool on)
        {
            lock (_lock)
            {
                bool ok = Get()?.SetBoost(on) == true;
                Logger.WriteLine($"MSI cooler boost {(on ? "on" : "off")}: {(ok ? "OK" : "failed")}");
                return ok;
            }
        }

        // Only touches the EC if a custom curve is currently active
        public static void Restore()
        {
            lock (_lock)
            {
                var map = Get();
                if (map != null && map.ReadMode() == MsiFanMap.ModeAdvanced) RestoreStock(map);
            }
        }

        private static void RestoreStock(MsiFanMap map)
        {
            var data = ReadBackup();
            if (data == null) { map.SetMode(MsiFanMap.ModeAuto); return; }
            map.SetMode(data[^1]);
            map.WriteTable(false, data.Take(MsiFanMap.TableLength).ToArray());
            map.WriteTable(true, data.Skip(MsiFanMap.TableLength).Take(MsiFanMap.TableLength).ToArray());
            Logger.WriteLine("MSI fans: stock curve restored");
        }
    }
}
