using System.IO.Compression;
using System.Text.Json;
using WolfDeck;

internal static class BoardChecks
{
    internal static async Task Run(string directory, CancellationToken token)
    {
        var root = Path.Combine(directory, "board-tests");
        var store = new BoardStore(root);
        var assets = new BoardAssets(Path.Combine(root, "assets"));
        var runtime = new BoardRuntime(store, assets);
        var device = Guid.NewGuid();
        var profile = store.Snapshot().Document.Profiles[0];
        var page = profile.Pages[0];
        var next = new DeckPage(Guid.NewGuid(), "Folder", page.Id, []);
        var tile = new DeckButton(Guid.NewGuid(), 0, "Enter", new(), null,
            [new("page", next.Id.ToString())], [], true);
        profile = profile with { Pages = [page with { Buttons = [tile] }, next] };
        store.Update(d => d with { Profiles = [profile], Assignments = [new(device, profile.Id)] });
        var loaded = new BoardStore(root).Snapshot().Document;
        Check(loaded.Profiles[0].Pages[0].Buttons[0].Id == tile.Id, "autosave did not survive reopen");

        var first = AsJson(await runtime.Handle(device, "board.get", AsJson(new { revision = "" }), token));
        Check(first.GetProperty("reset").GetBoolean(), "initial board missing");
        var rev = first.GetProperty("revision").GetString();
        store.Update(d => d with { Profiles = [profile with
            { Pages = [page with { Buttons = [tile with { Label = "Updated" }] }, next] }] });
        var delta = AsJson(await runtime.Handle(device, "board.get", AsJson(new { revision = rev }), token));
        Check(!delta.GetProperty("reset").GetBoolean() && delta.GetProperty("cells").GetArrayLength() == 1, "bad incremental update");
        var old = AsJson(await runtime.Handle(device, "board.press",
            AsJson(new { revision = rev, button = tile.Id, gesture = "tap" }), token));
        Check(old.GetProperty("status").GetString() == "denied", "stale view accepted");
        rev = delta.GetProperty("revision").GetString();
        var move = AsJson(await runtime.Handle(device, "board.press",
            AsJson(new { revision = rev, button = tile.Id, gesture = "tap" }), token));
        Check(move.GetProperty("status").GetString() == "ok", "configured navigation failed");
        var folder = AsJson(await runtime.Handle(device, "board.get", AsJson(new { revision = rev }), token));
        Check(folder.GetProperty("pageName").GetString() == "Folder", "folder did not open");

        var oldAction = new BoardAction("page", "back");
        var oldButton = tile with { Hold = [new("delay", "1", Approved: false)], Tap = [oldAction] };
        Check(oldButton.Allows(oldAction) && !oldButton.Allows(oldButton.Hold[0]), "legacy approval did not survive a pending action");
        var cleared = (oldButton with { Hold = [new("delay", "1", Approved: true)] }).WithoutApprovals();
        Check(!cleared.Allows(cleared.Tap[0]) && !cleared.Allows(cleared.Hold[0]), "import retained an approval");
        Check(WebTarget.TryParse("youtube.com/watch?v=example", out var url) && url!.Scheme == "https" &&
            !WebTarget.TryParse("file:///C:/Windows", out _) &&
            !WebTarget.TryParse("https://user@youtube.com/", out _), "web action validation failed");
        Check(KeyChord.Code("F24") == 0x87 && KeyChord.Name(0x34) == "4", "shortcut names did not round trip");
        string painting = new string('a', 64) + ".png";
        string automatic = new string('b', 64) + ".png";
        var pictured = tile with { Art = new(Asset: painting), AutoIcon = automatic };
        Check(pictured.Appearance(false).Asset == painting &&
            (pictured with { Art = pictured.Art with { Asset = null } }).Appearance(false).Asset == automatic,
            "automatic icon replaced custom artwork or could not be restored");

        var zip = Path.Combine(root, "safe.wolfdeck");
        assets.Export(zip, profile);
        var imported = assets.Import(zip);
        Check(imported.Id != profile.Id && imported.Pages[0].Buttons[0].Enabled == false,
            "import allowed side effects");
        using (var bad = ZipFile.Open(zip, ZipArchiveMode.Update)) bad.CreateEntry("../unexpected");
        try { _ = assets.Import(zip); throw new InvalidOperationException("unsafe archive accepted"); }
        catch (InvalidDataException) { }

        var sink = new Keys();
        Check(KeyChord.Pulse(sink, [17, 67], token) && sink.Held.Count == 0 &&
            sink.Events.SequenceEqual(["17 down", "67 down", "67 up", "17 up"]), "chord release failed");
        sink.Events.Clear();
        sink.FailAt = 67;
        Check(!KeyChord.Pulse(sink, [17, 67], token) && sink.Held.Count == 0 && sink.Events.Last() == "17 up",
            "partial injection did not release a modifier");
        using var cancellation = new CancellationTokenSource();
        sink.FailAt = 0;
        sink.AfterDown = cancellation.Cancel;
        try { _ = KeyChord.Pulse(sink, [17, 67], cancellation.Token); }
        catch (OperationCanceledException) { }
        Check(sink.Held.Count == 0, "cancellation did not release the acquired key");
        Console.WriteLine("PASS board save, per-device snapshot/delta, stale revision, navigation, safe import and key release");
    }

    internal static BoardRuntime CreateEmulatorBoard(string directory, string fixtures)
    {
        var root = Path.Combine(directory, "emulator-board");
        var store = new BoardStore(root);
        var assets = new BoardAssets(Path.Combine(root, "assets"));
        var profile = store.Snapshot().Document.Profiles[0];
        var page = profile.Pages[0];
        var next = new DeckPage(Guid.NewGuid(), "QA folder", page.Id, []);
        var buttons = new List<DeckButton>
        {
            new(Guid.NewGuid(), 0, "Open QA folder", new(), new(Color: "#0891B2"),
                [new("page", next.Id.ToString())], [], true)
        };
        foreach (var type in new[] { "mp4", "webm", "png", "jpg", "webp", "svg", "gif" })
        {
            string path = Path.Combine(fixtures, "phase3-media." + type);
            if (File.Exists(path)) buttons.Add(new DeckButton(Guid.NewGuid(), buttons.Count, type.ToUpperInvariant(),
                new(Asset: assets.ImportFile(path)), null, [], []));
        }
        store.Update(d => d with { Profiles = [profile with { Pages = [page with { Buttons = buttons.ToArray() }, next] }] });
        return new BoardRuntime(store, assets);
    }

    internal static BoardRuntime CreateEmulatorActions(string directory, int browserPort, string? icon)
    {
        var store = new BoardStore(directory);
        var assets = new BoardAssets(Path.Combine(directory, "media"));
        var profile = store.Snapshot().Document.Profiles[0];
        var page = profile.Pages[0];
        string? preview = icon is null ? null : assets.ImportFile(icon);
        store.Update(d => d with
        {
            Profiles = [profile with { Pages = [page with { Buttons =
            [
                new(Guid.NewGuid(), 0, "Web QA", new(), null, [new("web", $"http://127.0.0.1:{browserPort}/wolfdeck-test", true)],
                    [], AutoIcon: preview),
                new(Guid.NewGuid(), 1, "Shortcut QA", new(), null, [new("key", "CTRL+SHIFT+S", true)], [])
            ] }] }]
        });
        return new BoardRuntime(store, assets);
    }

    internal static BoardRuntime CreateDenseBoard(string directory, IntegrationHub integrations)
    {
        var store = new BoardStore(directory);
        var assets = new BoardAssets(Path.Combine(directory, "media"));
        var profile = store.Snapshot().Document.Profiles[0];
        var page = profile.Pages[0];
        var buttons = Enumerable.Range(0, 48).Select(slot => new DeckButton(Guid.NewGuid(), slot,
            slot == 0 ? "CPU" : slot == 1 ? "RAM" : $"K{slot + 1:00}", new(), null,
            slot is 0 or 1 ? [new("monitor", slot == 0 ? "cpu" : "ram")] : [], [])).ToArray();
        store.Update(d => d with { Profiles = [profile with { Rows = 6, Columns = 8, Gap = 6,
            Pages = [page with { Buttons = buttons }] }] });
        return new BoardRuntime(store, assets, integrations);
    }

    private static JsonElement AsJson(object data) => JsonSerializer.SerializeToElement(data, BoardStore.Json);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Keys : IKeySink
    {
        internal readonly HashSet<ushort> Held = [];
        internal readonly List<string> Events = [];
        internal ushort FailAt;
        internal Action? AfterDown;
        public bool IsDown(ushort key) => Held.Contains(key);
        public bool Send(ushort key, bool up)
        {
            if (!up && key == FailAt) return false;
            Events.Add($"{key} {(up ? "up" : "down")}");
            if (up) Held.Remove(key);
            else { Held.Add(key); AfterDown?.Invoke(); }
            return true;
        }
    }
}
