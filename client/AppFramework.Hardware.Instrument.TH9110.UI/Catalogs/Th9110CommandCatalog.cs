using AppFramework.UI.Controls;
using AppFramework.Hardware.Instrument.TH9110;
using static AppFramework.UI.Controls.InstrumentCatalog;

namespace AppFramework.Hardware.Instrument.TH9110.UI.Catalogs;

/// <summary>TH9110 绝缘耐压测试仪 SCPI 指令目录（核心常用指令；完整表格后续补充）。</summary>
public static class Th9110CommandCatalog
{
    public static IReadOnlyList<InstrumentCatalogNode> Build(bool english) => english
        ? BuildEnglish()
        : BuildChinese();

    private static IReadOnlyList<InstrumentCatalogNode> BuildChinese() =>
    [
        Group("通用命令（Common）", "SCPI IEEE 488.2 通用命令",
            Command(Th9110Commands.Identity, "查询仪器型号、序列号与版本信息"),
            Command("*RST", "复位仪器到出厂默认设置"),
            Command("*CLS", "清除状态与错误寄存器"),
            Command("*TRG", "触发一次测试")),
        Group("显示（DISPlay）", "显示页面控制",
            Command(Th9110Commands.DisplayPageQuery, "查询当前显示页面（TEST/SETUP/SYST/FILE/MAIN）"),
            Command("DISP:PAGE <page>", "切换显示页面")),
        Group("系统设置（SYSTem）", "触发方式设置",
            Command(Th9110Commands.TriggerModeQuery, "查询触发方式（0=手动 1=外部 2=总线）"),
            Command(Th9110Commands.TriggerModeSetBus, "设置触发方式为总线（BUS）"),
            Command("SYSTem:MEA:TRGMODE <0|1|2>", "设置触发方式：0=手动 1=外部 2=总线")),
        Group("直流耐压（FUNC:DC）", "步进1直流耐压参数查询与设置",
            Command(Th9110Commands.DcVoltageQuery, "查询步进1直流耐压电压（V）"),
            Command("FUNC:SOUR:STEP 1:DC:VOLT <v>", "设置步进1直流耐压电压（V）"),
            Command(Th9110Commands.DcCurrentUpperLimitQuery, "查询步进1直流耐压电流上限（mA）"),
            Command("FUNC:SOUR:STEP 1:DC:UPPC <ma>", "设置步进1直流耐压电流上限（mA）"),
            Command(Th9110Commands.DcTestTimeQuery, "查询步进1直流耐压测试时间（s）"),
            Command("FUNC:SOUR:STEP 1:DC:TTIM <s>", "设置步进1直流耐压测试时间（s）")),
        Group("绝缘电阻（FUNC:IR）", "步进1绝缘电阻参数查询与设置",
            Command(Th9110Commands.IrVoltageQuery, "查询步进1绝缘电阻测试电压（V）"),
            Command("FUNC:SOUR:STEP 1:IR:VOLT <v>", "设置步进1绝缘电阻测试电压（V）"),
            Command(Th9110Commands.IrResistanceLowerLimitQuery, "查询步进1绝缘电阻下限（MΩ）"),
            Command("FUNC:SOUR:STEP 1:IR:LOWR <mohm>", "设置步进1绝缘电阻下限（MΩ）"),
            Command(Th9110Commands.IrTestTimeQuery, "查询步进1绝缘电阻测试时间（s）"),
            Command("FUNC:SOUR:STEP 1:IR:TTIM <s>", "设置步进1绝缘电阻测试时间（s）")),
        Group("结果读取（FETCh）", "自动返回与测试结果读取",
            Command(Th9110Commands.AutoFetchQuery, "查询自动返回测量结果状态"),
            Command(Th9110Commands.AutoFetchEnable, "开启自动返回测量结果"),
            Command("FETCh:AUTO OFF", "关闭自动返回测量结果"),
            Command("FETCh?", "读取最近一次测试结果"))
    ];

    private static IReadOnlyList<InstrumentCatalogNode> BuildEnglish() =>
    [
        Group("Common", "SCPI IEEE 488.2 common commands",
            Command(Th9110Commands.Identity, "Query instrument model, serial number and firmware version"),
            Command("*RST", "Reset the instrument to factory defaults"),
            Command("*CLS", "Clear status and error registers"),
            Command("*TRG", "Trigger a test")),
        Group("Display (DISPlay)", "Display page control",
            Command(Th9110Commands.DisplayPageQuery, "Query the current display page (TEST/SETUP/SYST/FILE/MAIN)"),
            Command("DISP:PAGE <page>", "Select display page")),
        Group("System setup (SYSTem)", "Trigger mode configuration",
            Command(Th9110Commands.TriggerModeQuery, "Query trigger mode (0=manual 1=external 2=bus)"),
            Command(Th9110Commands.TriggerModeSetBus, "Set trigger mode to bus (BUS)"),
            Command("SYSTem:MEA:TRGMODE <0|1|2>", "Set trigger mode: 0=manual 1=external 2=bus")),
        Group("DC withstand (FUNC:DC)", "Step 1 DC withstand queries and settings",
            Command(Th9110Commands.DcVoltageQuery, "Query step 1 DC withstand voltage (V)"),
            Command("FUNC:SOUR:STEP 1:DC:VOLT <v>", "Set step 1 DC withstand voltage (V)"),
            Command(Th9110Commands.DcCurrentUpperLimitQuery, "Query step 1 DC withstand current upper limit (mA)"),
            Command("FUNC:SOUR:STEP 1:DC:UPPC <ma>", "Set step 1 DC withstand current upper limit (mA)"),
            Command(Th9110Commands.DcTestTimeQuery, "Query step 1 DC withstand test time (s)"),
            Command("FUNC:SOUR:STEP 1:DC:TTIM <s>", "Set step 1 DC withstand test time (s)")),
        Group("Insulation resistance (FUNC:IR)", "Step 1 insulation resistance queries and settings",
            Command(Th9110Commands.IrVoltageQuery, "Query step 1 insulation resistance test voltage (V)"),
            Command("FUNC:SOUR:STEP 1:IR:VOLT <v>", "Set step 1 insulation resistance test voltage (V)"),
            Command(Th9110Commands.IrResistanceLowerLimitQuery, "Query step 1 insulation resistance lower limit (MΩ)"),
            Command("FUNC:SOUR:STEP 1:IR:LOWR <mohm>", "Set step 1 insulation resistance lower limit (MΩ)"),
            Command(Th9110Commands.IrTestTimeQuery, "Query step 1 insulation resistance test time (s)"),
            Command("FUNC:SOUR:STEP 1:IR:TTIM <s>", "Set step 1 insulation resistance test time (s)")),
        Group("Fetch (FETCh)", "Auto-return and result readback",
            Command(Th9110Commands.AutoFetchQuery, "Query auto-return measurement result state"),
            Command(Th9110Commands.AutoFetchEnable, "Enable auto-return of measurement results"),
            Command("FETCh:AUTO OFF", "Disable auto-return of measurement results"),
            Command("FETCh?", "Read the latest test result"))
    ];
}
