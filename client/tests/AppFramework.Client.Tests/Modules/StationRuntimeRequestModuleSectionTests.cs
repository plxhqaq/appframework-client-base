using AppFramework.Module;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Client.Tests.Modules;

public sealed class StationRuntimeRequestModuleSectionTests
{
    [Fact]
    public void Request_DefaultsModuleSectionJsonToNull_AndAcceptsValue()
    {
        StationRuntimeRequest request = new("S1", 1, null, null, null, null)
        {
            RootServices = new ServiceCollection().BuildServiceProvider()
        };
        Assert.Null(request.ModuleSectionJson);

        StationRuntimeRequest withSection = new("S1", 1, null, null, null, null)
        {
            RootServices = request.RootServices,
            ModuleSectionJson = "{\"BarcodeLength\":19}"
        };
        Assert.Equal("{\"BarcodeLength\":19}", withSection.ModuleSectionJson);
    }
}
