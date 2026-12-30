using HidSharp;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GHelper.Intel
{
    // SteelSeries per-key RGB (1038:1122): single colour, per-key colours, SteelSeries effects.
    // Packet format and effect captures (msi_presets.json, the GE/GL63 set) from
    // https://github.com/Askannz/msi-perkeyrgb, MIT License, Copyright (c) 2018 Askannz
    public static class MsiKeyboard
    {
        private const int VendorId = 0x1038, ProductId = 0x1122, KeysPerRegion = 42;
        private static readonly object _lock = new();

        private static readonly (byte Id, byte[] Keys)[] Regions =
        {
            (0x2A, Range((4, 39), (58, 63))),                       // alphanumeric
            (0x0B, Range((40, 40), (49, 50), (100, 100), (135, 139), (144, 145))), // enter
            (0x18, Range((41, 48), (51, 57), (101, 101), (224, 230), (240, 240))), // modifiers
            (0x24, Range((64, 99))),                                // numpad
        };

        private static byte[] Range(params (int From, int To)[] spans)
            => spans.SelectMany(s => Enumerable.Range(s.From, s.To - s.From + 1)).Select(k => (byte)k).ToArray();

        // Internal keyboard: interface 0, the one that accepts the 524 byte colour report
        private static HidDevice? Find() => DeviceList.Local.GetHidDevices(VendorId, ProductId)
            .FirstOrDefault(d =>
            {
                try { return d.GetMaxFeatureReportLength() >= 524; }
                catch { return false; }
            });

        public const string Static = "static", PerKey = "perkey", Off = "off", EffectPrefix = "fx:";

        private static readonly Lazy<Dictionary<string, string[]>> _effects = new(() =>
        {
            using var stream = typeof(MsiKeyboard).Assembly.GetManifestResourceStream("GHelper.msi_presets.json");
            if (stream == null) return new();
            return JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream) ?? new();
        });

        public static IEnumerable<string> Effects => _effects.Value.Keys.OrderBy(k => k == "default" ? "" : k);

        // null until the user picks something: then the keyboard is left alone
        public static string? SavedMode
        {
            get
            {
                var mode = AppConfig.GetString("msi_kb_mode");
                if (mode != null) return mode;
                if (!AppConfig.Exists("msi_kb_level")) return null;
                return AppConfig.Get("msi_kb_level") == 0 ? Off : Static; // from 1.1.0 brightness levels
            }
        }

        public static Color SavedColor => Color.FromArgb(AppConfig.Get("msi_kb_color", Color.Red.ToArgb()));

        // Per-key colours, stored as "code:argb;code:argb"
        public static Dictionary<byte, Color> LoadKeys()
        {
            var keys = new Dictionary<byte, Color>();
            foreach (var pair in (AppConfig.GetString("msi_kb_keys") ?? "").Split(';'))
            {
                var p = pair.Split(':');
                if (p.Length == 2 && byte.TryParse(p[0], out var code) && int.TryParse(p[1], out var argb))
                    keys[code] = Color.FromArgb(argb);
            }
            return keys;
        }

        public static void SaveKeys(Dictionary<byte, Color> keys)
            => AppConfig.Set("msi_kb_keys", string.Join(";", keys.Select(k => $"{k.Key}:{k.Value.ToArgb()}")));

        internal static Func<string?> BootStamp = ReadBootStamp;

        // The keyboard cannot be read back, so compare with the record of the last write.
        // A new boot (Fast Startup included) makes the record stale.
        private static string? ReadBootStamp()
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo("wevtutil.exe",
                    "qe System /q:\"*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]\" /c:1 /rd:true /f:xml")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
                var match = Regex.Match(process!.StandardOutput.ReadToEnd(), "SystemTime=['\"]([^'\"]+)");
                return match.Success ? match.Groups[1].Value : null;
            }
            catch (Exception ex)
            {
                Logger.WriteLine("MSI keyboard: " + ex.Message);
                return null;
            }
        }

        // force: write even if nothing changed (user choice, resume from sleep)
        public static void ApplySaved(bool force = true)
        {
            lock (_lock) // read settings inside the lock so the newest choice wins
            {
                var mode = SavedMode;
                if (mode == null) return;

                var color = SavedColor;
                var boot = BootStamp();
                var wanted = $"{boot}|{mode}|{color.ToArgb()}|{AppConfig.GetString("msi_kb_keys")}";
                if (!force && boot != null && wanted == AppConfig.GetString("msi_kb_written")) return;

                bool sent;
                if (mode == Off) sent = Send(ColorPackets(_ => Color.Black));
                else if (mode == PerKey)
                {
                    var keys = LoadKeys();
                    sent = Send(ColorPackets(code => keys.TryGetValue(code, out var c) ? c : color));
                }
                else if (mode.StartsWith(EffectPrefix) && _effects.Value.TryGetValue(mode[EffectPrefix.Length..], out var packets))
                    sent = Send(packets.Select(Convert.FromHexString));
                else sent = Send(ColorPackets(_ => color));

                AppConfig.Set("msi_kb_written", sent ? wanted : "");
            }
        }

        private static IEnumerable<byte[]> ColorPackets(Func<byte, Color> colorOf)
        {
            foreach (var (id, keys) in Regions)
            {
                var packet = new byte[524];
                packet[0] = 0x0E;
                packet[2] = id;
                for (int i = 0; i < KeysPerRegion && i < keys.Length; i++)
                {
                    int at = 4 + i * 12;
                    var color = colorOf(keys[i]);
                    packet[at] = color.R;
                    packet[at + 1] = color.G;
                    packet[at + 2] = color.B;
                    packet[at + 9] = 0x01;
                    packet[at + 11] = keys[i];
                }
                packet[522] = 0x08;
                packet[523] = 0x39;
                yield return packet;
            }
        }

        // 524 byte packets are feature reports, the short ones are output reports
        private static bool Send(IEnumerable<byte[]> packets)
        {
            try
            {
                var device = Find();
                if (device == null)
                {
                    Logger.WriteLine("MSI keyboard: 1038:1122 colour interface not found");
                    return false;
                }

                using var stream = device.Open();
                foreach (var packet in packets)
                {
                    if (packet.Length == 524) stream.SetFeature(Fit(packet, device.GetMaxFeatureReportLength()));
                    else stream.Write(Fit(packet, device.GetMaxOutputReportLength()));
                    Thread.Sleep(10); // the controller misbehaves if rushed
                }

                var refresh = new byte[64];
                refresh[0] = 0x09;
                stream.Write(Fit(refresh, device.GetMaxOutputReportLength()));
                return true;
            }
            catch (Exception ex)
            {
                Logger.WriteLine("MSI keyboard: " + ex.Message);
                return false;
            }
        }

        // Windows expects a leading 0 report ID when the device does not number its reports
        private static byte[] Fit(byte[] packet, int length)
        {
            var buffer = new byte[length];
            Array.Copy(packet, 0, buffer, length > packet.Length ? 1 : 0, Math.Min(packet.Length, length));
            return buffer;
        }
    }
}
