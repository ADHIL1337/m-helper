using System.Management;

namespace GHelper.Helpers
{
    public static class CpuInfoHelper
    {
        public static bool IsIntelCpu()
        {
            using(var searcher = new ManagementObjectSearcher("select * from Win32_Processor"))
            {
                foreach(var item in searcher.Get())
                {
                    string name = item["Name"]?.ToString() ?? "";
                    if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }
    }
}