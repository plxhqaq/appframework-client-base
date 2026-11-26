

using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    [ConfigFile("PLCAddressSettings")]
    public class PLCAddressSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        private readonly int D_Offset = 0;
        public int WorkstationNumber { get; set; } = 24;
        public Dictionary<int, string> Address_Flag { get; set; } = [];
        public Dictionary<int, string> Address_Scan { get; set; } = [];
        public Dictionary<int, string> Address_Result { get; set; } = [];
        public Dictionary<int, string> Address_RotaryMotor_Current { get; set; } = [];
        public Dictionary<int, string> Address_StepperMotor_Current { get; set; } = [];

        /// <summary>
        /// 检查地址
        /// </summary>
        /// <returns>是否修改了内容</returns>
        public bool CheckAddress()
        {
            bool result = false;
            for (int i = 0; i < WorkstationNumber; i++)
            {
                if (!Address_Flag.ContainsKey(i + 1))
                {
                    Address_Flag.Add(i + 1, $"{650 + D_Offset + i * 2}");
                    result = true;
                }
                else
                {
                    if (string.IsNullOrEmpty(Address_Flag[i + 1]))
                    {
                        Address_Flag[i + 1] = $"{650 + D_Offset + i * 2}";
                        result = true;
                    }
                }

                if (!Address_Scan.ContainsKey(i + 1))
                {
                    Address_Scan.Add(i + 1, $"{600 + D_Offset + i * 2}");
                    result = true;
                }
                else
                {
                    if (string.IsNullOrEmpty(Address_Scan[i + 1]))
                    {
                        Address_Scan[i + 1] = $"{600 + D_Offset + i * 2}";
                        result = true;
                    }
                }

                if (!Address_Result.ContainsKey(i + 1))
                {
                    Address_Result.Add(i + 1, $"{700 + D_Offset + i * 2}");
                    result = true;
                }
                else
                {
                    if (string.IsNullOrEmpty(Address_Result[i + 1]))
                    {
                        Address_Result[i + 1] = $"{700 + D_Offset + i * 2}";
                        result = true;
                    }
                }

                if (!Address_RotaryMotor_Current.ContainsKey(i + 1))
                {
                    Address_RotaryMotor_Current.Add(i + 1, $"{400 + D_Offset + i * 2}");
                    result = true;
                }
                else
                {
                    if (string.IsNullOrEmpty(Address_RotaryMotor_Current[i + 1]))
                    {
                        Address_RotaryMotor_Current[i + 1] = $"{400 + D_Offset + i * 2}";
                        result = true;
                    }
                }

                if (!Address_StepperMotor_Current.ContainsKey(i + 1))
                {
                    Address_StepperMotor_Current.Add(i + 1, $"{500 + D_Offset + i * 2}");
                    result = true;
                }
                else
                {
                    if (string.IsNullOrEmpty(Address_StepperMotor_Current[i + 1]))
                    {
                        Address_StepperMotor_Current[i + 1] = $"{500 + D_Offset + i * 2}";
                        result = true;
                    }
                }
            }
            return result;
        }

        public void ResetToDefault()
        {
            CheckAddress();
        }
    }
}
