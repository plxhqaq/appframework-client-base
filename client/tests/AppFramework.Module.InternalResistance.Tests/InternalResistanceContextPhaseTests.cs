using AppFramework.Data.Processing.Models;
using AppFramework.Module.InternalResistance;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Protocol;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceContextPhaseTests
{
    [Fact]
    public void GetPhase_MapsWaitAndTesting()
    {
        InternalResistanceContext context = new(
            1, "S1", "P", string.Empty, string.Empty,
            new InternalResistanceStationSection(),
            new NullWordAccess());

        Assert.Equal(RuntimePhase.Idle, context.GetPhase(InternalResistanceStates.Wait));
        Assert.Equal(RuntimePhase.RunForward, context.GetPhase(InternalResistanceStates.Testing));
        Assert.Equal(RuntimePhase.Other, context.GetPhase("Unknown"));
    }

    private sealed class NullWordAccess : IPlcWordAccess
    {
        public Task<ushort> ReadWordAsync(string address, CancellationToken ct) => Task.FromResult<ushort>(0);
        public Task WriteWordAsync(string address, ushort value, CancellationToken ct) => Task.CompletedTask;
        public Task<string> ReadStringAsync(string address, int length, CancellationToken ct) => Task.FromResult(string.Empty);
    }
}
