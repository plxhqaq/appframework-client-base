using System.IO;
using System.Runtime.CompilerServices;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.Model;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Testing;
using AppFramework.Module.InsulationResistance.UI.ViewModels;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Notifications;
using ReactiveUI.Builder;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistanceStationViewModelTests
{
    static InsulationResistanceStationViewModelTests() => RxAppBuilder.CreateReactiveUIBuilder().WithWpf().BuildApp();

    [Fact]
    public void SelectedProfile_ShowsChannelPlaceholders_AndClearingRemovesThem()
    {
        string configDirectory = Path.Combine(Path.GetTempPath(), "ins-station-vm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDirectory);
        try
        {
            using ConfigManager config = new(new ConfigOptions
            {
                BaseDirectory = configDirectory,
                EnableFileWatcher = false
            });
            FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
            InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
                InsulationResistanceDefinition.Instance, plc, InsulationResistanceFakes.CreateRegistry(plc));
            context.AttachMachine(new RecordingStateMachine());
            context.ProfileName = string.Empty;
            context.Profile = null;
            context.StationSettings.SubStations.Clear();
            context.StationSettings.SubStations.Add(new InsulationResistanceSubStation
            {
                Name = "工位1",
                Enabled = true
            });
            TestProfile profile = new()
            {
                ProfileName = "P-INS",
                ModuleId = context.ModuleId,
                ModuleSection = new InsulationResistanceProfileSection
                {
                    Channels =
                    [
                        .. Enumerable.Range(1, 6).Select(id => new InsulationResistanceChannelConfig
                        {
                            ChannelId = id,
                            Label = id == 2 ? string.Empty : $"CH{id}",
                            LowerLimit = 1,
                            UpperLimit = 100,
                            Enabled = true
                        })
                    ]
                }
            };
            using InsulationResistanceStationViewModel viewModel = new(
                context,
                new SingleProfileManager(profile),
                config,
                new ImmediatePersistence(),
                new SilentNotification(),
                (SysSharedResources)RuntimeHelpers.GetUninitializedObject(typeof(SysSharedResources)));

            Assert.Equal("--", viewModel.Cards[0].OverallText);
            Assert.Empty(viewModel.Cards[0].Readings);

            viewModel.SelectedProfile = "P-INS";

            InsulationResistanceSubStationCardViewModel card = viewModel.Cards[0];
            Assert.Equal(Enumerable.Range(1, 6), card.Readings.Select(r => r.ChannelId));
            Assert.Equal("CH2", card.Readings[1].Label);
            Assert.Equal("--", card.Readings[0].ValueText);
            Assert.Equal("--", card.Readings[0].ResultText);
            Assert.Equal(2, card.ReadingColumnCount);
            Assert.Equal("--", card.Barcode);
            Assert.Equal("--", card.OverallText);
            Assert.Null(card.IsOk);

            viewModel.SelectedProfile = string.Empty;

            Assert.Empty(card.Readings);
            Assert.Equal(1, card.ReadingColumnCount);
            Assert.Empty(card.ReadingColumns[0].Rows);
        }
        finally
        {
            try
            {
                if (Directory.Exists(configDirectory))
                {
                    Directory.Delete(configDirectory, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class ImmediatePersistence : ITestResultPersistenceService
    {
        public Task<PersistenceSaveResult> SaveAsync(TestResultPersistenceContext context) =>
            Task.FromResult(PersistenceSaveResult.Ok(context.SerialNumber));
    }

    private sealed class SingleProfileManager(params TestProfile[] profiles) : IProfileManager
    {
        public event EventHandler? ProfilesChanged { add { } remove { } }
        public string ProfilesDirectory => string.Empty;
        public IReadOnlyList<string> GetAllProfileNames() => [.. profiles.Select(p => p.ProfileName)];
        public IReadOnlyList<string> GetProfileNamesByModule(string moduleId) =>
            [.. profiles.Where(p => string.Equals(p.ModuleId, moduleId, StringComparison.Ordinal)).Select(p => p.ProfileName)];
        public IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId) =>
            [.. profiles.Where(p => string.Equals(p.ModuleId, moduleId, StringComparison.Ordinal))];
        public TestProfile? GetProfile(string name) =>
            profiles.FirstOrDefault(p => string.Equals(p.ProfileName, name, StringComparison.Ordinal));
        public void SaveProfile(TestProfile profile) => throw new NotSupportedException();
        public TestProfile Create(string moduleId, string name) => throw new NotSupportedException();
        public bool DeleteProfile(string name) => throw new NotSupportedException();
        public bool Exists(string name) => GetProfile(name) is not null;
        public IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath) => throw new NotSupportedException();
        public void ExportProfilesToFile(IReadOnlyList<string> names, string filePath) => throw new NotSupportedException();
    }

    private sealed class SilentNotification : INotificationService
    {
        public void Info(string message) { }
        public void Success(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
        public void WarningGlobal(string message) { }
        public void RaiseCard(string key, AppMessageLevel level, string title, string message, bool ack, bool sticky = false) { }
    }
}
