using Blitztext.Core.History;
using Blitztext.Core.Settings;
using Blitztext.Core.Text;
using Blitztext.Core.Workflows;

namespace Blitztext.Core.Tests;

public class CustomModeTests
{
    [Fact]
    public void OwnModesRoundTripWithShortcutsRulesAndEnter()
    {
        var container = new SettingsContainer();
        var mode = CustomModeTemplate.Email.MakeMode();
        container.App.CustomModes.Add(mode);
        container.App.CustomHotkeys[mode.Type.Key] = new KeyCombo(ModifierKeys.Ctrl | ModifierKeys.Alt, 0x45, "E");
        container.App.PressReturnModes.Add(mode.Type.Key);
        container.App.AppModeRules.Add(new AppModeRule { ProcessName = "outlook.exe", AppName = "Outlook", Mode = mode.Type });
        container.App.GermanVariant = GermanVariant.Swiss;
        container.App.PillPosition = new PillPosition(100, 200);

        var loaded = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(container));

        var back = Assert.Single(loaded.App.CustomModes);
        Assert.Equal(mode, back);
        Assert.True(back.Type.IsCustom);
        Assert.Equal(mode.Type, loaded.App.AppModeRules.Single().Mode);
        Assert.Equal("Strg + Alt + E", loaded.App.Hotkey(mode.Type)?.DisplayLabel);
        Assert.True(loaded.App.PressesReturn(mode.Type));
        Assert.False(loaded.App.PressesReturn(WorkflowType.TapTalk));
        Assert.Equal(GermanVariant.Swiss, loaded.App.GermanVariant);
        Assert.Equal(new PillPosition(100, 200), loaded.App.PillPosition);
        Assert.Contains(mode.Type, loaded.App.AllModes());
        Assert.Contains(mode.Type, loaded.App.ResolvedHotkeys().Keys);
    }

    [Fact]
    public void OwnModesWithoutShortcutHaveNone()
    {
        var settings = new AppSettings();
        var mode = CustomMode.New("Notiz");
        settings.CustomModes.Add(mode);
        Assert.Null(settings.Hotkey(mode.Type));
        Assert.DoesNotContain(mode.Type, settings.ResolvedHotkeys().Keys);
        Assert.False(mode.HasInstruction);
        Assert.True(settings.ModeExists(mode.Type));
        Assert.False(settings.ModeExists(WorkflowType.Custom("custom-gone")));
    }

    [Fact]
    public void KeysTellBuiltInAndOwnModesApart()
    {
        Assert.Equal(WorkflowType.TextImprover, WorkflowTypes.FromKey("textImprover"));
        var custom = WorkflowTypes.FromKey("custom-ABC");
        Assert.NotNull(custom);
        Assert.Equal(WorkflowKind.Custom, custom.Value.Kind);
        Assert.Null(WorkflowTypes.FromKey("nonsense"));
        Assert.True(WorkflowType.TextImprover.EditsTranscript());
        Assert.False(custom.Value.EditsTranscript());
    }
}

public class UnfinishedRecordingStoreTests : IDisposable
{
    private sealed class XorProtector : IDataProtector
    {
        public byte[] Protect(byte[] data) => data.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[]? Unprotect(byte[] data) => Protect(data);
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "blitztext-tests-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private UnfinishedRecordingStore Store() => new(_directory, new XorProtector(), () => _now);

    [Fact]
    public void KeepsAndReturnsTheRecording()
    {
        var store = Store();
        var samples = Enumerable.Range(0, 32_000).Select(i => (float)Math.Sin(i / 10.0)).ToArray();
        var kept = store.Add(samples, WorkflowType.TextImprover, "Modell konnte nicht geladen werden");

        var latest = Assert.Single(store.Recordings);
        Assert.Equal(kept.Id, latest.Id);
        Assert.Equal(WorkflowType.TextImprover, latest.Workflow);
        Assert.Equal(2, latest.Seconds, 3);
        Assert.Equal(samples, store.Samples(kept.Id));

        store.Delete(kept.Id);
        Assert.Empty(store.Recordings);
        Assert.Null(store.Samples(kept.Id));
    }

    [Fact]
    public void DeletesRecordingsAfter24Hours()
    {
        var store = Store();
        store.Add(new float[1600], WorkflowType.TapTalk, "Fehler");
        _now = _now.AddHours(23);
        Assert.Single(store.Recordings);
        _now = _now.AddHours(2);
        Assert.Empty(store.Recordings);
        Assert.Empty(Directory.EnumerateFiles(_directory));
    }

    [Fact]
    public void KeepsOnlyTheNewestFew()
    {
        var store = Store();
        for (var i = 0; i < UnfinishedRecordingStore.MaximumCount + 2; i++)
        {
            _now = _now.AddMinutes(1);
            store.Add(new float[160], WorkflowType.TapTalk, $"Fehler {i}");
        }
        Assert.Equal(UnfinishedRecordingStore.MaximumCount, store.Recordings.Count);
        Assert.Equal(_now, store.Latest!.CreatedAt);
    }

    [Fact]
    public void FilesAreNotPlainAudio()
    {
        var store = Store();
        var kept = store.Add([0.5f, 0.25f], WorkflowType.TapTalk, "Fehler");
        var raw = File.ReadAllBytes(Directory.EnumerateFiles(_directory).Single());
        Assert.False(raw.AsSpan().IndexOf(BitConverter.GetBytes(0.5f)) >= 0 && raw.AsSpan().IndexOf("Fehler"u8) >= 0);
        Assert.NotNull(store.Samples(kept.Id));
    }
}
