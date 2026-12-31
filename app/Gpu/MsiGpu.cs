using GHelper.Helpers;

namespace GHelper.Gpu
{
    // MSI Optimus laptops have no ASUS Eco switch: Eco here disables the NVIDIA device in Windows
    public static class MsiGpu
    {
        private static string PowerShell(string command) =>
            ProcessHelper.RunCMD("powershell", "-Command \"" + command + "\"", timeoutMs: 30000) ?? "";

        // null when there is no NVIDIA display device or the query failed
        public static (string id, bool enabled)? Find()
        {
            try
            {
                string output = PowerShell(
                    "Get-PnpDevice -Class Display | Where-Object InstanceId -like 'PCI\\VEN_10DE*' | " +
                    "ForEach-Object { $_.InstanceId + '|' + $_.Problem }");

                string[] parts = output.Split('\n')[0].Trim().Split('|');
                if (parts.Length != 2 || !parts[0].StartsWith("PCI\\")) return null;
                return (parts[0], !parts[1].Contains("DISABLED"));
            }
            catch (Exception ex)
            {
                Logger.WriteLine("MSI GPU query: " + ex.Message);
                return null;
            }
        }

        // True only if Windows reports the new state afterwards
        public static bool Set(bool enable)
        {
            var gpu = Find();
            if (gpu is null) return false;

            string verb = enable ? "Enable-PnpDevice" : "Disable-PnpDevice";
            PowerShell($"{verb} -InstanceId '{gpu.Value.id}' -Confirm:$false");

            bool ok = Find()?.enabled == enable;
            Logger.WriteLine($"MSI GPU {verb}: {(ok ? "OK" : "failed")}");
            return ok;
        }
    }
}
