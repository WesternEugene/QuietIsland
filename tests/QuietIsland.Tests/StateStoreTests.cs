using System.Text.Json;
using QuietIsland.Core;
using Xunit;

namespace QuietIsland.Tests;

public sealed class StateStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "quiet-island-state-" + Guid.NewGuid().ToString("N"));
    public record TestState(string Value = "default");

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }

    [Fact]
    public void CorruptMainFileFallsBackToTheBackupAndIsKeptAside()
    {
        var store = new StateStore<TestState>(directory);
        store.Save(new("first")); store.Save(new("second"));
        File.WriteAllText(Path.Combine(directory, "state.json"), "{broken, user data");

        var state = store.Load();
        store.Save(state);

        Assert.Equal("first", state.Value);
        Assert.Contains(Directory.GetFiles(directory, "state.corrupt.*.json"), file => File.ReadAllText(file) == "{broken, user data");
    }

    [Fact]
    public void WrongTypedJsonCannotReplaceTheGoodBackup()
    {
        var store = new StateStore<TestState>(directory);
        store.Save(new("first")); store.Save(new("second"));
        File.WriteAllText(Path.Combine(directory, "state.json"), "{\"Value\":{\"wrong\":true}}");

        Assert.Equal("first", store.Load().Value);
        store.Save(new("third"));
        var backup = JsonSerializer.Deserialize<TestState>(File.ReadAllText(Path.Combine(directory, "state.backup.json")));
        Assert.Equal("first", backup!.Value);
    }
}
