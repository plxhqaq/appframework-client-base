using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;

namespace AppFramework.Client.Tests.Hardware;

public sealed class InstrumentDeviceResolverTests
{
    [Fact]
    public void Resolve_RequiredType_RejectsSameNamedInstrumentOfOtherType()
    {
        FakeInstrument wrong = new("Shared", "LcrSerial");
        FakeInstrument expected = new("Expected", "TH2518A30");
        using HardwareRegistry registry = new();
        registry.Register(wrong);
        registry.Register(expected);

        IInstrumentDevice? resolved = InstrumentDeviceResolver.Resolve(registry, "Shared", "TH2518A30");

        Assert.Same(expected, resolved);
    }

    [Fact]
    public void Resolve_AllowedTypes_PrefersBoundNameWithinAllowedSet()
    {
        FakeInstrument first = new("First", "TH2518A30");
        FakeInstrument bound = new("Bound", "Keithley2602");
        using HardwareRegistry registry = new();
        registry.Register(first);
        registry.Register(bound);

        HashSet<string> allowed = new(StringComparer.OrdinalIgnoreCase) { "TH2518A30", "Keithley2602" };
        IInstrumentDevice? resolved = InstrumentDeviceResolver.Resolve(registry, "bound", allowed);

        Assert.Same(bound, resolved);
    }

    [Fact]
    public void Resolve_EmptyAllowedSet_ReturnsNull()
    {
        FakeInstrument instrument = new("Instrument-1", "TH2518A30");
        using HardwareRegistry registry = new();
        registry.Register(instrument);

        IInstrumentDevice? resolved = InstrumentDeviceResolver.Resolve(
            registry, "Instrument-1", new HashSet<string>());

        Assert.Null(resolved);
    }

    [Fact]
    public void FindAllowed_RequiredType_IsCaseInsensitiveAndFiltersCategory()
    {
        FakeInstrument expected = new("Instrument-1", "th2518a30");
        FakeInstrument wrongType = new("Instrument-2", "LcrSerial");
        using HardwareRegistry registry = new();
        registry.Register(expected);
        registry.Register(wrongType);

        IReadOnlyList<IInstrumentDevice> matches =
            InstrumentDeviceResolver.FindAllowed(registry, "TH2518A30");

        Assert.Same(expected, Assert.Single(matches));
    }

    private sealed class FakeInstrument(string name, string typeId)
        : HardwareDeviceBase(name, typeId, "FakeInstrument", HardwareCategory.Instrument), IInstrumentDevice
    {
        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task SendAsync(string command, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived { add { } remove { } }
    }
}
