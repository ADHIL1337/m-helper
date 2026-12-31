using GHelper.Helpers;
using Microsoft.Win32;

namespace GHelper.Intel
{
    // Intel backend for the stock Fans + Power window (MSI laptops).
    // Uses the same per mode settings as ASUS: limit_total, limit_slow, cpu_uv, igpu_uv.
    public static class IntelCpu
    {
        public static readonly bool IsTarget = Detect();

        private static IntelTuning? _tuning;
        private static readonly object _lock = new();
        private static System.Threading.Timer? _stableTimer;
        private static bool _uvApplied;
        private static bool _tempApplied;

        // Exists while freshly applied settings are still unproven.
        private static readonly string Marker = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MHelper", "intel_tune.pending");

        private static bool Detect()
        {
            if (PawnIO.CpuInfo.IsAMD) return false;
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return key?.GetValue("SystemManufacturer")?.ToString()?.Contains("Micro-Star") == true;
        }

        private static IntelTuning? Get()
        {
            lock (_lock)
            {
                if (_tuning != null || !ProcessHelper.IsUserAdministrator()) return _tuning;
                try
                {
                    var msr = new PawnIO.IntelMsr();
                    if (msr.Initialize(System.Reflection.Assembly.GetExecutingAssembly()))
                        _tuning = new IntelTuning(msr);
                    else
                    {
                        msr.Dispose();
                        Logger.WriteLine("Intel: PawnIO unavailable");
                    }
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("Intel: " + ex.Message);
                }
                return _tuning;
            }
        }

        // Limits the laptop had before M-Helper changed anything.
        public static (int pl1, int pl2) DefaultPower()
        {
            lock (_lock)
            {
                var tuning = Get();
                var original = tuning?.OriginalPower();
                if (original.HasValue) return original.Value;
                var now = tuning?.ReadPower();
                return now.HasValue ? (now.Value.pl1, now.Value.pl2) : (45, 60);
            }
        }

        // Returns the applied PL1, or 0 if it failed.
        public static int ApplyPower()
        {
            lock (_lock)
            {
                var tuning = Get();
                if (tuning == null) return 0;

                var (def1, def2) = DefaultPower();
                int pl1 = Math.Clamp(AppConfig.GetMode("limit_total", def1), IntelTuning.MinPL1, IntelTuning.MaxPL1);
                int pl2 = Math.Clamp(AppConfig.GetMode("limit_slow", def2), Math.Max(IntelTuning.MinPL2, pl1), IntelTuning.MaxPL2);

                Arm();
                bool ok = tuning.SetPower(pl1, pl2);
                Logger.WriteLine($"Intel power {pl1}/{pl2}W: {(ok ? "OK" : "rejected")}");
                return ok ? pl1 : 0;
            }
        }

        public static void RestorePower()
        {
            lock (_lock) Get()?.RestorePower();
        }

        // Offset the laptop had before M-Helper first changed it
        private static int BiosTempOffset(int current)
        {
            int saved = AppConfig.Get("tcc_bios_offset");
            if (saved >= 0) return saved;
            AppConfig.Set("tcc_bios_offset", current);
            return current;
        }

        // Empty string when there is nothing to do
        private static string ApplyTemp(IntelTuning tuning)
        {
            int limit = AppConfig.GetMode("intel_temp");
            bool wanted = limit >= IntelTuning.MinTemp && limit < IntelTuning.MaxTemp;
            // A lowered limit survives an app restart, so "default" must still write once the slider was used
            if (!wanted && !_tempApplied && AppConfig.Get("tcc_bios_offset") < 0) return "";

            var now = tuning.ReadTemp();
            if (!now.HasValue) return "Temp limit: blocked";

            int bios = BiosTempOffset(now.Value.offset);
            // Never allow hotter than the BIOS setting
            int offset = wanted ? Math.Max(bios, now.Value.tjMax - limit) : bios;

            if (wanted) Arm();
            bool ok = tuning.SetTempOffset(offset);
            if (ok) _tempApplied = wanted;

            string result = $"Temp limit {now.Value.tjMax - offset}C: {(ok ? "OK" : "blocked")}";
            Logger.WriteLine("Intel " + result);
            return result;
        }

        public static string ApplyUV()
        {
            lock (_lock)
            {
                var tuning = Get();
                if (tuning == null) return "PawnIO driver not available";

                int cpu = Math.Clamp(AppConfig.GetMode("cpu_uv", 0), IntelTuning.MinUV, 0);
                int gpu = Math.Clamp(AppConfig.GetMode("igpu_uv", 0), IntelTuning.MinGpuUV, 0);

                string temp = ApplyTemp(tuning);

                // Nothing asked and nothing of ours to clear: leave other tools' values alone
                if (cpu == 0 && gpu == 0 && !_uvApplied) return temp.Length > 0 ? temp : "Offsets are 0 mV";

                Arm();
                bool core = tuning.SetOffset(IntelTuning.PlaneCore, cpu);
                bool cache = tuning.SetOffset(IntelTuning.PlaneCache, cpu);
                bool igpu = tuning.SetOffset(IntelTuning.PlaneGpu, gpu);
                _uvApplied = cpu != 0 || gpu != 0;

                string result = $"CPU UV {cpu}mV: {(core && cache ? "OK" : "blocked")}\niGPU UV {gpu}mV: {(igpu ? "OK" : "blocked")}";
                Logger.WriteLine("Intel " + result.Replace('\n', ' '));
                return temp.Length > 0 ? result + "\n" + temp : result;
            }
        }

        public static void ResetUV()
        {
            lock (_lock)
            {
                var tuning = Get();
                if (tuning == null) return;

                if (_tempApplied)
                {
                    int bios = AppConfig.Get("tcc_bios_offset");
                    if (bios >= 0 && tuning.SetTempOffset(bios)) _tempApplied = false;
                }

                if (!_uvApplied) return;
                tuning.SetOffset(IntelTuning.PlaneCore, 0);
                tuning.SetOffset(IntelTuning.PlaneCache, 0);
                tuning.SetOffset(IntelTuning.PlaneGpu, 0);
                _uvApplied = false;
            }
        }

        public static string ReadLimits()
        {
            lock (_lock)
            {
                var tuning = Get();
                if (tuning == null) return "Run as administrator with PawnIO installed";
                var power = tuning.ReadPower();
                var temp = tuning.ReadTemp();
                return $"Temp limit: {temp?.tjMax - temp?.offset}C\n" +
                       $"PL1: {power?.pl1}W | PL2: {power?.pl2}W{(power?.locked == true ? " (locked by BIOS)" : "")}\n" +
                       $"Core: {tuning.ReadOffset(IntelTuning.PlaneCore)}mV | iGPU: {tuning.ReadOffset(IntelTuning.PlaneGpu)}mV";
            }
        }

        private static long BootTime() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() - Environment.TickCount64 / 1000;

        private static void Arm()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Marker)!);
                File.WriteAllText(Marker, $"{BootTime()} {GHelper.Mode.Modes.GetCurrent()}");
                _stableTimer?.Dispose();
                _stableTimer = new System.Threading.Timer(_ => Confirm(), null, TimeSpan.FromMinutes(3), Timeout.InfiniteTimeSpan);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("Intel marker: " + ex.Message);
            }
        }

        public static void Confirm()
        {
            try { File.Delete(Marker); } catch { }
        }

        // A marker left over from an earlier boot means those settings likely crashed the laptop.
        public static void CheckLastRun()
        {
            try
            {
                if (!File.Exists(Marker)) return;
                var parts = File.ReadAllText(Marker).Split(' ');
                if (long.TryParse(parts[0], out long boot) && Math.Abs(BootTime() - boot) > 30 && parts.Length > 1)
                {
                    AppConfig.Set("auto_uv_" + parts[1], 0);
                    AppConfig.Set("auto_apply_power_" + parts[1], 0);
                    Logger.WriteLine("Intel: unclean restart after applying, auto apply disabled for mode " + parts[1]);
                    Confirm();
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine("Intel marker: " + ex.Message);
            }
        }
    }
}
