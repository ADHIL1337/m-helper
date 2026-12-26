using HidSharp;

namespace GHelper.Intel
{
    // SteelSeries per-key RGB (1038:1122), driven as one zone. Steady colour only.
    // Packet format from https://github.com/Askannz/msi-perkeyrgb (msiprotocol.py)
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

        public static bool SetColor(Color color)
        {
            lock (_lock)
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
                    foreach (var (id, keys) in Regions)
                    {
                        var packet = new byte[524];
                        packet[0] = 0x0E;
                        packet[2] = id;
                        for (int i = 0; i < KeysPerRegion && i < keys.Length; i++)
                        {
                            int at = 4 + i * 12;
                            packet[at] = color.R;
                            packet[at + 1] = color.G;
                            packet[at + 2] = color.B;
                            packet[at + 9] = 0x01;
                            packet[at + 11] = keys[i];
                        }
                        packet[522] = 0x08;
                        packet[523] = 0x39;

                        stream.SetFeature(Fit(packet, device.GetMaxFeatureReportLength()));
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
        }

        // Windows expects a leading 0 report ID when the device does not number its reports
        private static byte[] Fit(byte[] packet, int length)
        {
            var buffer = new byte[length];
            Array.Copy(packet, 0, buffer, length > packet.Length ? 1 : 0, Math.Min(packet.Length, length));
            return buffer;
        }

        // Brightness is done by scaling the colour
        public static void ApplySaved()
        {
            if (!AppConfig.Exists("msi_kb_level")) return; // leave the keyboard alone until the user picks
            int level = Math.Clamp(AppConfig.Get("msi_kb_level", 3), 0, 3);
            var c = SavedColor;
            SetColor(Color.FromArgb(c.R * level / 3, c.G * level / 3, c.B * level / 3));
        }

        public static Color SavedColor => Color.FromArgb(AppConfig.Get("msi_kb_color", Color.Red.ToArgb()));
    }
}
