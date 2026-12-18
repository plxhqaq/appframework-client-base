using AppFramework.Hardware.Instrument.UC2836B.UI.Catalogs;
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
    public void Uc2836BCatalog_ContainsManualCommandsAndGroups()
    {
        IReadOnlyList<InstrumentCatalogNode> zh = Uc2836BCommandCatalog.Build(english: false);

        Assert.True(zh.Count >= 9);
        AssertCommands(zh,
            "*IDN?",
            "DISPlay:LINE \"Resistor meas\"",
            "FUNCtion:IMPedance CPD",
            "LIST:BIAS:CURRent 1A,2A",
            "CORRection:LOAD:TYPE?",
            "CORRection:SPOT1:LOAD:STANdard 100,0",
            "COMParator:SEQuence:BIN 10,20,30,40,50",
            "DCRR 0",
            "MMEMory:STOR:STATe 1");
    }

    [Fact]
    public void Th2518Catalog_ContainsGeneralizedChannelAndStorageCommands()
    {
        IReadOnlyList<InstrumentCatalogNode> zh = Th2518CommandCatalog.Build(english: false);

        Assert.True(zh.Count >= 8);
        AssertCommands(zh,
            "*IDN?",
            "FUNC:MUNIT UNIT1",
            "CHAN8:STAT?",
            "CHAN8:STAT ON|OFF",
            "CHAN8:ASSIGN 1,1,2",
            "CHAN8:RES:ATOL:UPP 10.5",
            "CHAN8:RES:ATOL:LOW 0.5",
            "SYST:SAVE 1,TEST",
            "SYST:LOAD 1");
    }

    [Fact]
    public void Th2690Catalog_ContainsAllManualGroupKeyCommands()
    {
        IReadOnlyList<InstrumentCatalogNode> zh = Th2690CommandCatalog.Build(english: false);

        Assert.True(zh.Count >= 15);
        AssertCommands(zh,
            "*IDN?",
            "*FACT",
            "FUNC:FUNC RES",
            "FUNC:SRC ON|OFF",
            "CURR:RANGE 2",
            "CHAR:LEVEL 2",
            "SRC:TRIG",
            "FILT:MODE OFF|AVER|MED|SLIDE",
            "MATH:ITEMS NONE",
            "WAVE:GRAPH:AUTOR ON|OFF",
            "BIN:SETBIN 1,OFF,OUT,4,8,0.1,-0.1",
            "VSFUNC:LSET 10,1.2,2.2",
            "SYS:ENVI:DATETIME 2021,8,10,9,25,30",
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
            "FUNC:MODE 1",
            "FUNC:SOUR:STEP 1:AC:VOLT 1000",
            "FUNC:SOUR:STEP 1:DC:RAMP ON|OFF",
            "FUNC:SOUR:STEP 1:IR:RANG 0",
            "FUNC:SOUR:STEP 1:PA:MESSAge HELLO!",
            "FUNC:SOUR:STEP 1:OS:GET",
            "FUNC:BREAK:STEP 10",
            "FUNC:BREAK:SAVE",
            "SYSTem:MEA:TRGMODE 2",
            "SYSTem:ENV:DATE 2026 12 18",
            "USB:COPY TEST1",
            Th9110Commands.AutoFetchQuery,
            "FETCh?");
    }

    [Theory]
    [MemberData(nameof(CatalogNames))]
    public void Catalog_CommandsAreRunnableExamplesWithoutPlaceholders(string name)
    {
        (IReadOnlyList<InstrumentCatalogNode> zh, IReadOnlyList<InstrumentCatalogNode> en) = Build(name);

        foreach (string command in Flatten(zh).Concat(Flatten(en)).Select(i => i.Command))
        {
            Assert.DoesNotContain("<", command, StringComparison.Ordinal);
            Assert.DoesNotContain(">", command, StringComparison.Ordinal);
        }
    }

    private static (IReadOnlyList<InstrumentCatalogNode> Zh, IReadOnlyList<InstrumentCatalogNode> En) Build(string name)
        => name switch
        {
            "Lcr" => (Uc2836BCommandCatalog.Build(false), Uc2836BCommandCatalog.Build(true)),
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
