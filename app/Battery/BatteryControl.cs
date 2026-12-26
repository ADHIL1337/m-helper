using GHelper.Helpers;
using Microsoft.Win32;
using System.Diagnostics;

namespace GHelper.Battery
{
    public static class BatteryControl
    {

        static bool _chargeFull = AppConfig.Is("charge_full");
        public static bool chargeFull
        {
            get
            {
                return _chargeFull;
            }
            set
            {
                AppConfig.Set("charge_full", value ? 1 : 0);
                _chargeFull = value;
            }
        }

        public static void ToggleBatteryLimitFull()
        {
            if (chargeFull) SetBatteryChargeLimit();
            else SetBatteryLimitFull();
        }

        public static void SetBatteryLimitFull()
        {
            if (MsiBattery.IsTarget)
            {
                if (!ProcessHelper.IsUserAdministrator())
                {
                    ProcessHelper.RunAsAdmin("battery_full");
                    return;
                }
                chargeFull = MsiBattery.SetLimit(100);
            }
            else
            {
                chargeFull = true;
                Program.acpi.DeviceSet(AsusACPI.BatteryLimit, 100, "BatteryLimit");
            }
            Program.settingsForm.VisualiseBatteryFull();
        }

        public static void UnSetBatteryLimitFull()
        {
            chargeFull = false;
            Logger.WriteLine("Battery fully charged");
            // The MSI EC keeps 100% until told otherwise, so put the limit back
            if (MsiBattery.IsTarget) SetBatteryChargeLimit();
            Program.settingsForm.Invoke(Program.settingsForm.VisualiseBatteryFull);
        }

        public static void AutoBattery(bool init = false)
        {
            if (chargeFull && !init) SetBatteryLimitFull();
            else SetBatteryChargeLimit();
        }

        public static void SetAsusChargeLimit(int value)
        {
            if (!ProcessHelper.IsUserAdministrator()) return;
            const string keyPath = @"SOFTWARE\ASUS\ASUS System Control Interface\AsusOptimization\ASUS Keyboard Hotkeys";
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(keyPath, writable: true);
                key?.SetValue("ChargingRate", value, RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"Failed to set ChargingRate: {ex.Message}");
            }
        }

        public static void SetBatteryChargeLimit(int setLimit = -1)
        {
            int limit = setLimit;
            if (limit < 0) limit = AppConfig.Get("charge_limit");
            if (limit < 40 || limit > 100) return;

            if (AppConfig.IsChargeLimit6080())
            {
                if (limit > 85) limit = 100;
                else if (limit >= 80) limit = 80;
                else if (limit < 60) limit = 60;
            }

            if (MsiBattery.IsTarget)
            {
                if (!ProcessHelper.IsUserAdministrator())
                {
                    // Changed by the user: save it and let the elevated instance apply it
                    if (setLimit > 0)
                    {
                        AppConfig.Set("charge_limit", limit);
                        chargeFull = false;
                        AppConfig.Flush();
                        ProcessHelper.RunAsAdmin("battery");
                    }
                }
                else if (!MsiBattery.SetLimit(limit))
                {
                    Program.settingsForm.VisualiseBattery(AppConfig.Get("charge_limit", 100));
                    return;
                }
            }
            else
            {
                if (setLimit > 0) SetAsusChargeLimit(limit);
                Program.acpi.DeviceSet(AsusACPI.BatteryLimit, limit, "BatteryLimit");
            }

            AppConfig.Set("charge_limit", limit);
            chargeFull = false;

            Program.settingsForm.VisualiseBattery(limit);
        }

        public static void BatteryReport()
        {
            var reportDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            try
            {
                var cmd = new Process();
                cmd.StartInfo.WorkingDirectory = reportDir;
                cmd.StartInfo.UseShellExecute = false;
                cmd.StartInfo.CreateNoWindow = true;
                cmd.StartInfo.FileName = "powershell";
                cmd.StartInfo.Arguments = "powercfg /batteryreport; explorer battery-report.html";
                cmd.Start();
            }
            catch (Exception ex)
            {
                Logger.WriteLine(ex.Message);
            }
        }

    }
}
