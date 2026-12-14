using System.Collections.Generic;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 新建项目时可选的 CPU 型号。
    /// Openness 的 CreateWithItem 需要精确的 TypeIdentifier("OrderNumber:订货号/V固件版本"),
    /// 而不同机器装的固件版本不同,所以每个型号都准备了一组版本号逐个尝试。
    /// </summary>
    internal sealed class PlcModelOption
    {
        public string Display;
        public string[] OrderNumbers;
        public string[] Versions;

        public override string ToString()
        {
            return Display;
        }

        public IList<string> BuildTypeIdentifiers()
        {
            List<string> ids = new List<string>();
            foreach (string orderNumber in OrderNumbers)
            {
                foreach (string version in Versions)
                {
                    ids.Add("OrderNumber:" + orderNumber + "/V" + version);
                }
            }

            return ids;
        }
    }

    internal static class PlcModelCatalog
    {
        private static readonly string[] Plc1200Versions = { "4.7", "4.6", "4.5", "4.4", "4.3", "4.2", "4.1", "4.0" };
        private static readonly string[] Plc1500Versions = { "2.9", "2.8", "2.7", "2.6", "2.5", "2.4", "2.3", "2.2", "2.1", "2.0", "1.8" };

        public static List<PlcModelOption> GetOptions()
        {
            return new List<PlcModelOption>
            {
                new PlcModelOption
                {
                    // 1200 全系合成一项:订货号按「最可能成功」排,1214C DC/DC/DC 放最前
                    Display = "S7-1200 系列(推荐,无需机架)",
                    OrderNumbers = new[]
                    {
                        "6ES7 214-1AG40-0XB0", // 1214C DC/DC/DC
                        "6ES7 215-1AG40-0XB0", // 1215C DC/DC/DC
                        "6ES7 212-1AE40-0XB0", // 1212C DC/DC/DC
                        "6ES7 211-1AE40-0XB0", // 1211C DC/DC/DC
                        "6ES7 211-1BE40-0XB0", // 1211C DC/DC/RLY
                        "6ES7 214-1BG40-0XB0", // 1214C DC/DC/RLY
                        "6ES7 215-1BG40-0XB0", // 1215C DC/DC/RLY
                        "6ES7 217-1AG40-0XB0"  // 1217C DC/DC/DC
                    },
                    Versions = Plc1200Versions
                },
                new PlcModelOption
                {
                    Display = "S7-1500 CPU 1511-1 PN",
                    OrderNumbers = new[]
                    {
                        "6ES7 511-1AK02-0AB0",
                        "6ES7 511-1AK01-0AB0"
                    },
                    Versions = Plc1500Versions
                },
                new PlcModelOption
                {
                    Display = "S7-1500 CPU 1513-1 PN",
                    OrderNumbers = new[]
                    {
                        "6ES7 513-1AL02-0AB0",
                        "6ES7 513-1AL01-0AB0"
                    },
                    Versions = Plc1500Versions
                },
                new PlcModelOption
                {
                    Display = "S7-1500 CPU 1515-2 PN",
                    OrderNumbers = new[]
                    {
                        "6ES7 515-2AM02-0AB0",
                        "6ES7 515-2AM01-0AB0"
                    },
                    Versions = Plc1500Versions
                },
                new PlcModelOption
                {
                    Display = "S7-1500 CPU 1516-3 PN/DP",
                    OrderNumbers = new[]
                    {
                        "6ES7 516-3AN02-0AB0",
                        "6ES7 516-3AN01-0AB0"
                    },
                    Versions = Plc1500Versions
                },
                new PlcModelOption
                {
                    Display = "S7-1500 CPU 1517-3 PN/DP",
                    OrderNumbers = new[]
                    {
                        "6ES7 517-3AP00-0AB0"
                    },
                    Versions = Plc1500Versions
                },
                new PlcModelOption
                {
                    Display = "S7-1500 CPU 1518-4 PN/DP",
                    OrderNumbers = new[]
                    {
                        "6ES7 518-4AP00-0AB0"
                    },
                    Versions = Plc1500Versions
                },
                new PlcModelOption
                {
                    Display = "ET200SP CPU 1510SP-1 PN",
                    OrderNumbers = new[]
                    {
                        "6ES7 510-1DJ01-0AB0"
                    },
                    Versions = Plc1500Versions
                },
                new PlcModelOption
                {
                    Display = "ET200SP CPU 1512SP-1 PN",
                    OrderNumbers = new[]
                    {
                        "6ES7 512-1DK01-0AB0"
                    },
                    Versions = Plc1500Versions
                }
            };
        }
    }
}
