using AppFramework.Hardware.Instrument.LcrSerial.UI.Catalogs;
using AppFramework.Hardware.Instrument.TH2518A30.UI.Catalogs;
using AppFramework.Hardware.Instrument.TH2690.UI.Catalogs;
using AppFramework.Hardware.Instrument.TH9110;
using AppFramework.Hardware.Instrument.TH9110.UI.Catalogs;
using AppFramework.UI.Controls;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

public sealed class InstrumentCommandCatalogTests
{
    public static TheoryData<string> CatalogNames => new()
    {
        "Lcr",
        "Th2518",
        "Th2690",
        "Th9110"
    };

    [Theory]
    [MemberData(nameof(CatalogNames))]
    public void Catalog_ChineseAndEnglish_AreStructurallyConsistentAndComplete(string name)
    {
        (IReadOnlyList<InstrumentCatalogNode> zh, IReadOnlyList<InstrumentCatalogNode> en) = Build(name);

        List<(string Group, string Command, string Description)> zhItems = Flatten(zh);
        List<(string Group, string Command, string Description)> enItems = Flatten(en);

        Assert.NotEmpty(zh);
        Assert.Equal(zh.Count, en.Count);
        for (int i = 0; i < zh.Count; i++)
        {
            InstrumentCatalogGroup zhGroup = (InstrumentCatalogGroup)zh[i];
            InstrumentCatalogGroup enGroup = (InstrumentCatalogGroup)en[i];
            Assert.Equal(zhGroup.Children.Count, enGroup.Children.Count);
            Assert.Equal(
                zhGroup.Children.Cast<InstrumentCommandItem>().Select(c => c.Command),
                enGroup.Children.Cast<InstrumentCommandItem>().Select(c => c.Command));
        }
        Assert.Equal(zhItems.Select(i => i.Command), enItems.Select(i => i.Command));
        Assert.True(zhItems.Count >= 40, $"{name} catalog unexpectedly small: {zhItems.Count}");

        foreach ((string group, string command, string description) in zhItems.Concat(enItems))
        {
            Assert.False(string.IsNullOrWhiteSpace(group));
            Assert.False(string.IsNullOrWhiteSpace(command));
            Assert.False(string.IsNullOrWhiteSpace(description));
        }

        foreach (InstrumentCatalogNode node in zh.Concat(en))
        {
            InstrumentCatalogGroup group = Assert.IsType<InstrumentCatalogGroup>(node);
            Assert.False(string.IsNullOrWhiteSpace(group.Title));
            Assert.False(string.IsNullOrWhiteSpace(group.Description));
            Assert.NotEmpty(group.Children);
            Assert.All(group.Children, child => Assert.IsType<InstrumentCommandItem>(child));
        }

        Assert.Equal(zhItems.Count, InstrumentCatalog.CountCommands(zh));
        Assert.Equal(enItems.Count, InstrumentCatalog.CountCommands(en));
    }

    [Theory]
    [MemberData(nameof(CatalogNames))]
    public void Catalog_Commands_AreUniqueWithinInstrument(string name)
    {
        (IReadOnlyList<InstrumentCatalogNode> zh, _) = Build(name);
        List<string> commands = Flatten(zh).Select(i => i.Command).ToList();
        IEnumerable<string> duplicates = commands
            .GroupBy(c => c, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);

        Assert.Empty(duplicates);
    }

    [Fact]
    public void LcrCatalog_ContainsManualCommandsAndGroups()
    {
        IReadOnlyList<InstrumentCatalogNode> zh = LcrCommandCatalog.Build(english: false);

        Assert.True(zh.Count >= 9);
        AssertCommands(zh,
            "*IDN?",
            "DISPlay:LINE \"<string>\"",
            "FUNCtion:IMPedance <function>",
            "LIST:BIAS:CURRent <value>[,<value>...]",
            "CORRection:LOAD:TYPE?",
            "CORRection:SPOT<n>:LOAD:STANdard <REF.A>,<REF.B>",
            "COMParator:SEQuence:BIN <BIN1_low>,<BIN1_high>,<BIN2_high>...",
            "DCRR <value>",
            "MMEMory:STOR:STATe <value>");
    }

    [Fact]
    public void Th2518Catalog_ContainsGeneralizedChannelAndStorageCommands()
    {
        IReadOnlyList<InstrumentCatalogNode> zh = Th2518CommandCatalog.Build(english: false);

        Assert.True(zh.Count >= 8);
        AssertCommands(zh,
            "*IDN?",
            "FUNC:MUNIT UNIT<n>",
            "CHAN<n>:STAT ON|OFF",
            "CHAN<n>:ASSIGN <unit>,<highTerm>,<lowTerm>",
            "CHAN<n>:RES:<mode>:UPP <value>",
            "CHAN<n>:RES:<mode>:LOW <value>",
            "SYST:SAVE <index>,<name>",
            "SYST:LOAD <index>");
    }

    [Fact]
    public void Th2690Catalog_ContainsAllManualGroupKeyCommands()
    {
        IReadOnlyList<InstrumentCatalogNode> zh = Th2690CommandCatalog.Build(english: false);

        Assert.True(zh.Count >= 15);
        AssertCommands(zh,
            "*IDN?",
            "*FACT",
            "FUNC:FUNC <function>",
            "FUNC:SRC ON|OFF",
            "CURR:RANGE <1-11>",
            "CHAR:LEVEL <1-4>",
            "SRC:TRIG",
            "FILT:MODE OFF|AVER|MED|SLIDE",
            "MATH:ITEMS <item>",
            "WAVE:GRAPH:AUTOR ON|OFF",
            "BIN:SETBIN <n>,<ON|OFF>,<IN|OUT>,<b>,<c>,<d>,<e>",
            "VSFUNC:LSET <index>,<voltage>,<time>",
            "SYS:ENVI:DATETIME <y>,<m>,<d>,<h>,<min>,<s>",
            "HAND:PIN1:SIG START|STOP|RESET|SRCON|SRCOFF|SRCTRG",
            "HAND:PIN4:LEV LEVEL|PULSE",
            "FETCH:ALL_S?");
    }

    [Fact]
    public void Th9110Catalog_ContainsAllManualGroupKeyCommands()
    {
        IReadOnlyList<InstrumentCatalogNode> zh = Th9110CommandCatalog.Build(english: false);

        Assert.True(zh.Count >= 13);
        AssertCommands(zh,
            Th9110Commands.Identity,
            "FUNC:START",
            "*STOP",
            "FUNC:MODE <0|1>",
            "FUNC:SOUR:STEP <sn>:AC:VOLT <50..5000>",
            "FUNC:SOUR:STEP <sn>:DC:RAMP ON|OFF",
            "FUNC:SOUR:STEP <sn>:IR:RANG <0..6>",
            "FUNC:SOUR:STEP <sn>:PA:MESSAge <message>",
            "FUNC:SOUR:STEP <sn>:OS:GET",
            "FUNC:BREAK:STEP <2..999>",
            "FUNC:BREAK:SAVE",
            "SYSTem:MEA:TRGMODE <0|1|2>",
            "SYSTem:ENV:DATE <yyyy MM dd>",
            "USB:COPY <name>",
            Th9110Commands.AutoFetchQuery,
            "FETCh?");
    }

    private static (IReadOnlyList<InstrumentCatalogNode> Zh, IReadOnlyList<InstrumentCatalogNode> En) Build(string name)
        => name switch
        {
            "Lcr" => (LcrCommandCatalog.Build(false), LcrCommandCatalog.Build(true)),
            "Th2518" => (Th2518CommandCatalog.Build(false), Th2518CommandCatalog.Build(true)),
            "Th2690" => (Th2690CommandCatalog.Build(false), Th2690CommandCatalog.Build(true)),
            "Th9110" => (Th9110CommandCatalog.Build(false), Th9110CommandCatalog.Build(true)),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null)
        };

    private static List<(string Group, string Command, string Description)> Flatten(IReadOnlyList<InstrumentCatalogNode> nodes)
    {
        List<(string, string, string)> items = [];
        foreach (InstrumentCatalogNode node in nodes)
        {
            InstrumentCatalogGroup group = (InstrumentCatalogGroup)node;
            foreach (InstrumentCommandItem item in group.Children.Cast<InstrumentCommandItem>())
            {
                items.Add((group.Title, item.Command, item.Description));
            }
        }
        return items;
    }

    private static void AssertCommands(IReadOnlyList<InstrumentCatalogNode> catalog, params string[] expected)
    {
        HashSet<string> actual = Flatten(catalog).Select(i => i.Command).ToHashSet(StringComparer.Ordinal);
        foreach (string command in expected)
        {
            Assert.Contains(command, actual);
        }
    }
}
