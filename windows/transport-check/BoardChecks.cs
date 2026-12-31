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
        var modern = tile with { Art = tile.Art with { Icon = "landing", IconSize = 42 },
            ActiveArt = tile.Art with { Icon = "rocket", IconColor = "#17DDF2" } };
        Check(modern.Allows(modern.Tap[0]) && modern.Appearance(false).Icon == "landing" &&
            modern.Appearance(true).Icon == "rocket" && !loaded.Profiles[0].Rectangular, "presentation or legacy board defaults changed");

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
        Check(KeyChord.TryParse("CTRL+SHIFT+F24", out var legacyKeys) && legacyKeys[2].Key.VirtualKey == 0x87 &&
            KeyChord.TryParse("ALT+4", out _) && !KeyChord.TryParse("CTRL+CTRL", out _), "invalid legacy shortcuts");
        var leftCtrl = new KeyboardKey(0xA2, 0x1D);
        var rightAlt = new KeyboardKey(0xA5, 0x38, true);
        var enye = new KeyboardKey(0xC0, 0x27);
        var divide = new KeyboardKey(0x6F, 0x35, true);
        var capture = new ChordCapture();
        foreach (var key in new[] { leftCtrl, rightAlt, enye, divide })
            Check(!capture.Record(key, false), "capture completed before release");
        Check(!capture.Record(divide, false) && capture.Transitions.Count == 4, "auto-repeat was recorded");
        Check(!capture.Record(enye, true) && !capture.Record(divide, true) && !capture.Record(rightAlt, true) &&
            capture.Record(leftCtrl, true), "release order was not captured");
        string recorded = KeyChord.Encode(capture.Transitions);
        Check(KeyChord.TryParse(recorded, out var decoded) && decoded.SequenceEqual(capture.Transitions) &&
            !KeyChord.TryParse(recorded[..^4], out _), "new shortcut did not round trip or accepted a missing release");
        var many = Enumerable.Range(0x41, 12).Select(vk => (ushort)vk);
        Check(KeyChord.TryParse(KeyChord.Encode(KeyChord.FromVirtualKeys(many)), out var wide) && wide.Length == 24,
            "chord still has a small key-count limit");
        var navigation = KeyboardKey.FromMessage(0x2D, 0x01520001);
        var numpad = KeyboardKey.FromMessage(0x2D, 0x00520001);
        Check(navigation.Extended && !numpad.Extended && navigation.Scan == numpad.Scan, "numpad position was lost");
        Check(new ChordCapture().Record(new(0x13, 0x45), false) &&
            new ChordCapture().Record(new(0x2C, 0x37, true), true), "special Windows key messages were not captured");
        KeyboardKey[] representative =
        [
            new(0x41, 0x1E), new(0x32, 0x03), enye, new(0xBA, 0x1A), new(0xBD, 0x0C),
            new(0x65, 0x4C), new(0x6A, 0x37), new(0x6B, 0x4E), new(0x6D, 0x4A), divide,
            new(0x70, 0x3B), new(0x87, 0x76), new(0x25, 0x4B, true), new(0x21, 0x49, true),
            new(0x22, 0x51, true), new(0x23, 0x4F, true), new(0x24, 0x47, true), navigation,
            new(0x2E, 0x53, true), new(0x1B, 1), new(0x09, 0x0F), new(0x0D, 0x1C),
            new(0x0D, 0x1C, true), new(0x08, 0x0E), new(0x20, 0x39), new(0x14, 0x3A),
            new(0x90, 0x45, true), new(0x91, 0x46), new(0x2C, 0x37, true), new(0x13, 0x45),
            new(0x5D, 0x5D, true), new(0xB3, 0x22, true), new(0x5B, 0x5B, true), new(0x5C, 0x5C, true),
            new(0xA0, 0x2A), new(0xA1, 0x36), leftCtrl, new(0xA3, 0x1D, true), new(0xA4, 0x38), rightAlt
        ];
        foreach (var key in representative)
        {
            KeyTransition[] single = [new(key), new(key, true)];
            Check(KeyChord.TryParse(KeyChord.Encode(single), out var roundTrip) &&
                roundTrip.SequenceEqual(single), $"keyboard category round trip failed for VK {key.VirtualKey:X2}");
        }
        var recordedProfile = profile with { Pages = [page with { Buttons = [tile with
            { Tap = [new("key", recorded, true)] }] }, next] };
        store.Update(d => d with { Profiles = [recordedProfile] });
        var reloaded = new BoardStore(root).Snapshot().Document.Profiles[0].Pages[0].Buttons[0];
        Check(reloaded.Tap[0].Target == recorded, "encoded shortcut did not survive storage");
        var boardView = AsJson(await runtime.Handle(Guid.NewGuid(), "board.get", AsJson(new { revision = "" }), token));
        Check(boardView.GetProperty("cells").GetArrayLength() > 0 &&
            !boardView.GetRawText().Contains("keys1:", StringComparison.Ordinal), "shortcut material was sent to Android");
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
        var legacy = KeyChord.FromVirtualKeys([17, 67]);
        Check(KeyChord.Pulse(sink, legacy, token) && sink.Held.Count == 0 &&
            sink.Events.SequenceEqual(["17 down", "67 down", "67 up", "17 up"]), "chord release failed");
        sink.Events.Clear();
        Check(KeyChord.Pulse(sink, decoded, token) && sink.Events.SequenceEqual(decoded.Select(step =>
            $"{step.Key.VirtualKey} {(step.Up ? "up" : "down")}")), "native sequence did not follow recorded release order");
        Check(KeyChord.BeginRecording(), "recorder did not become active");
        try { Check(!KeyChord.Pulse(sink, legacy, token), "shortcut executed while recording"); }
        finally { KeyChord.EndRecording(); }
        sink.Events.Clear();
        sink.FailAt = 67;
        Check(!KeyChord.Pulse(sink, legacy, token) && sink.Held.Count == 0 && sink.Events.Last() == "17 up",
            "partial injection did not release a modifier");
        using var cancellation = new CancellationTokenSource();
        sink.FailAt = 0;
        sink.AfterDown = cancellation.Cancel;
        try { _ = KeyChord.Pulse(sink, legacy, cancellation.Token); }
        catch (OperationCanceledException) { }
        Check(sink.Held.Count == 0, "cancellation did not release the acquired key");
        await CheckMomentaryShortcut(token);
        await CheckProfileSwitch(root, token);
        await CheckMobileSelection(root, token);
        Console.WriteLine("PASS board save, per-device snapshot/delta, stale revision, navigation, safe import and key release");
    }

    private static async Task CheckMomentaryShortcut(CancellationToken token)
    {
        Check(KeyChord.TryParse("ALT+9", out var chord) && KeyChord.CanHold(chord), "ALT+9 is not holdable");
        var sink = new Keys();
        var device = Guid.NewGuid();
        var touch = Guid.NewGuid();
        try
        {
            Check(KeyChord.StartHold(device, touch, sink, chord!, token), "momentary shortcut did not start");
            Check(sink.Events.SequenceEqual(["18 down", "57 down"]), "keys released before the finger lifted");
            Check(!KeyChord.BeginRecording() && !KeyChord.RenewHold(Guid.NewGuid(), touch), "hold ownership not enforced");
            KeyChord.EndHold(device, Guid.NewGuid());
            Check(sink.Held.SetEquals([18, 57]), "unrelated release interrupted the shortcut");
            await Task.Delay(750, token);
            Check(KeyChord.RenewHold(device, touch), "active hold could not renew");
            await Task.Delay(600, token);
            Check(sink.Events.SequenceEqual(["18 down", "57 down"]), "renewal retriggered or released the shortcut");
            KeyChord.EndHold(device, touch);
            Check(sink.Events.SequenceEqual(["18 down", "57 down", "57 up", "18 up"]), "lift did not release in reverse order");

            var released = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            sink.AfterUp = key => { if (key == 18) released.TrySetResult(true); };
            Check(KeyChord.StartHold(device, touch, sink, chord!, token), "second hold did not start");
            await released.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
            Check(!KeyChord.RenewHold(device, touch) && sink.Held.Count == 0, "expired hold survived");

            using var connection = new CancellationTokenSource();
            released = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Check(KeyChord.StartHold(device, touch, sink, chord!, connection.Token), "connected hold did not start");
            connection.Cancel();
            await released.Task.WaitAsync(TimeSpan.FromMilliseconds(850), token);
            Check(sink.Held.Count == 0, "disconnect left keys pressed");
        }
        finally { KeyChord.EndHold(device, touch); }
        Console.WriteLine("PASS ALT+9 down/renew/up, ownership, expiry and disconnect");
    }

    private static async Task CheckProfileSwitch(string root, CancellationToken token)
    {
        var path = Path.Combine(root, "profile-switch");
        var store = new BoardStore(path);
        var assets = new BoardAssets(Path.Combine(path, "media"));
        var runtime = new BoardRuntime(store, assets);
        var first = store.Snapshot().Document.Profiles[0];
        var second = BoardStore.NewProfile("Second profile", "Second home");
        var folder = new DeckPage(Guid.NewGuid(), "Video folder", second.Pages[0].Id, []);
        var image = assets.ImportPng(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j7ZkAAAAASUVORK5CYII="));
        var video = new string('a', 64) + ".mp4";
        File.WriteAllBytes(Path.Combine(path, "media", video), []);
        var move = new DeckButton(Guid.NewGuid(), 0, "Open folder", new(Asset: image), null,
            [new("page", folder.Id.ToString())], [], true);
        var media = new DeckButton(Guid.NewGuid(), 0, "Video", new(Asset: video), null, [], []);
        second = second with { Pages = [second.Pages[0] with { Buttons = [move] }, folder with { Buttons = [media] }] };
        var phone = Guid.NewGuid();
        var other = Guid.NewGuid();
        var shared = Guid.NewGuid();
        store.Update(d => d with { Profiles = [first, second], Assignments = [new(other, first.Id)] });
        async Task<JsonElement> Get(BoardRuntime board, Guid id, string? revision = "") =>
            AsJson(await board.Handle(id, "board.get", AsJson(new { revision }), token));
        var before = await Get(runtime, phone);
        store.SelectProfile(phone, second.Id);
        var switched = await Get(runtime, phone, before.GetProperty("revision").GetString());
        Check(switched.GetProperty("reset").GetBoolean() &&
            switched.GetProperty("profileName").GetString() == second.Name && runtime.Find(phone, image) is not null,
            "windows selection did not publish the new profile and authorized image");
        Check((await Get(runtime, other)).GetProperty("profileName").GetString() == first.Name &&
            runtime.Find(other, image) is null, "other phone inherited the targeted profile");
        var navigation = AsJson(new { direction = "next", revision = switched.GetProperty("revision").GetString() });
        var staleNavigation = AsJson(new { direction = "next", revision = "stale" });
        Check(AsJson(await runtime.Handle(phone, "board.navigate", staleNavigation, token))
            .GetProperty("status").GetString() == "denied", "stale page navigation was accepted");
        Check(AsJson(await runtime.Handle(phone, "board.navigate", navigation, token))
            .GetProperty("status").GetString() == "ok", "advertised page navigation failed");
        var navigated = await Get(runtime, phone);
        Check(navigated.GetProperty("previousPage").GetBoolean() && !navigated.GetProperty("nextPage").GetBoolean() &&
            navigated.GetProperty("pageName").GetString() == folder.Name &&
            (await Get(runtime, other)).GetProperty("pageName").GetString() == first.Pages[0].Name,
            "navigation did not stay within the device profile");
        _ = await runtime.Handle(phone, "board.navigate", AsJson(new
        {
            direction = "previous", revision = navigated.GetProperty("revision").GetString()
        }), token);
        switched = await Get(runtime, phone);
        _ = await runtime.Handle(phone, "board.press", AsJson(new
        {
            button = move.Id, gesture = "tap", revision = switched.GetProperty("revision").GetString()
        }), token);
        var reopened = await Get(runtime, phone);
        Check(reopened.GetProperty("pageName").GetString() == folder.Name &&
            runtime.Find(phone, video) is not null && runtime.Find(phone, image) is null, "folder or media on reconnect incorrect");
        store.SelectProfile(Guid.Empty, second.Id);
        var restarted = new BoardRuntime(new BoardStore(path), assets);
        Check((await Get(restarted, phone)).GetProperty("profileName").GetString() == second.Name &&
            (await Get(restarted, shared)).GetProperty("profileName").GetString() == second.Name &&
            (await Get(restarted, other)).GetProperty("profileName").GetString() == first.Name,
            "device assignments or common profile did not survive a restart");
        Console.WriteLine("PASS profile switch on next board.get, two independent assignments, folder media and reconnect");
    }

    private static async Task CheckMobileSelection(string root, CancellationToken token)
    {
        var path = Path.Combine(root, "mobile-selection");
        var store = new BoardStore(path);
        var assets = new BoardAssets(Path.Combine(path, "media"));
        var classic = new DeckButton(Guid.NewGuid(), 0, "Opening", new(), null, [], []);
        var cabin = classic with { Id = Guid.NewGuid(), Label = "Cabin tile", Cabin = new("command") };
        var first = store.Snapshot().Document.Profiles[0];
        first = first with { Pages = [first.Pages[0] with { Buttons = [classic], AlternateButtons = [cabin] }] };
        var second = BoardStore.NewProfile("Streaming", "Live");
        var phone = Guid.NewGuid();
        var other = Guid.NewGuid();
        store.Update(d => d with { Profiles = [first, second] });
        var runtime = new BoardRuntime(store, assets);

        async Task<JsonElement> Get(BoardRuntime board, Guid device) =>
            AsJson(await board.Handle(device, "board.get", AsJson(new { revision = "" }), token));
        async Task<string?> Select(string kind, string value, JsonElement snapshot) =>
            AsJson(await runtime.Handle(phone, "board.select", AsJson(new
            {
                kind, value, revision = snapshot.GetProperty("revision").GetString()
            }), token)).GetProperty("status").GetString();
        static Guid Cell(JsonElement snapshot) => snapshot.GetProperty("cells")[0].GetProperty("id").GetGuid();

        var before = await Get(runtime, phone);
        Check(before.GetProperty("profiles").GetArrayLength() == 2 &&
            before.GetProperty("canShowClassic").GetBoolean() && before.GetProperty("canShowCabin").GetBoolean() &&
            Cell(before) == classic.Id, "selector options are missing");
        Check(await Select("mode", "cabin", before) == "ok", "cabin selection failed");
        var after = await Get(runtime, phone);
        Check(after.GetProperty("isCabin").GetBoolean() && Cell(after) == cabin.Id &&
            Cell(await Get(runtime, other)) == classic.Id, "mode did not stay local to the phone");
        Check(await Select("mode", "classic", before) == "denied", "stale selection was accepted");
        var hiddenTile = AsJson(await runtime.Handle(phone, "board.press", AsJson(new
        {
            button = classic.Id, gesture = "tap", revision = after.GetProperty("revision").GetString()
        }), token));
        Check(hiddenTile.GetProperty("status").GetString() == "denied", "hidden classic tile accepted in cabin");
        Check(await Select("mode", "classic", after) == "ok" && Cell(await Get(runtime, phone)) == classic.Id,
            "returning to classic failed");
        Check(await Select("profile", second.Id.ToString(), await Get(runtime, phone)) == "ok" &&
            (await Get(runtime, phone)).GetProperty("profileId").GetGuid() == second.Id &&
            (await Get(runtime, other)).GetProperty("profileId").GetGuid() == first.Id,
            "profile switch changed the wrong device");
        var selected = await Get(runtime, phone);
        Check(!selected.GetProperty("canShowCabin").GetBoolean() &&
            await Select("mode", "cabin", selected) == "denied", "unconfigured cabin accepted");
        var restarted = new BoardRuntime(new BoardStore(path), assets);
        Check((await Get(restarted, phone)).GetProperty("profileId").GetGuid() == second.Id &&
            (await Get(restarted, other)).GetProperty("profileId").GetGuid() == first.Id &&
            store.Snapshot().Document.Profiles[0].Pages[0].AlternateButtons?[0].Id == cabin.Id,
            "profile did not persist or mode altered the saved design");
        Console.WriteLine("PASS mobile profile and mode selection, isolation, persistence and stale/hidden command rejection");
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
        var ctrl = new KeyboardKey(0xA3, 0x1D, true);
        var letter = new KeyboardKey(0xC0, 0x27);
        string physical = KeyChord.Encode([new(ctrl), new(letter), new(letter, true), new(ctrl, true)]);
        store.Update(d => d with
        {
            Profiles = [profile with { Pages = [page with { Buttons =
            [
                new(Guid.NewGuid(), 0, "Web QA", new(), null, [new("web", $"http://127.0.0.1:{browserPort}/wolfdeck-test", true)],
                    [], AutoIcon: preview),
                new(Guid.NewGuid(), 1, "Shortcut QA", new(), null, [new("key", "CTRL+SHIFT+S", true)], []),
                new(Guid.NewGuid(), 2, "Physical shortcut QA", new(), null, [new("key", physical, true)], [])
            ] }] }]
        });
        return new BoardRuntime(store, assets);
    }

    internal static BoardRuntime CreateDenseBoard(string directory, IntegrationHub integrations, bool design = false)
    {
        var store = new BoardStore(directory);
        var assets = new BoardAssets(Path.Combine(directory, "media"));
        var profile = store.Snapshot().Document.Profiles[0];
        var page = profile.Pages[0];
        var buttons = Enumerable.Range(0, 48).Select(slot => new DeckButton(Guid.NewGuid(), slot,
            slot == 0 ? "CPU" : slot == 1 ? "RAM" : $"K{slot + 1:00}", new(), null,
            slot is 0 or 1 ? [new("monitor", slot == 0 ? "cpu" : "ram")] : [], [])).ToArray();
        if (design)
        {
            var sample = new (string Label, string Icon, string Color)[]
            {
                ("Inicio", "home", "#18DDF2"), ("Archivos", "folder", "#FFE35D"), ("Reproducir", "play", "#39F4D4"),
                ("Navegador", "web", "#E1F7FF"), ("Silenciar", "mute", "#F5FAFF"), ("Volumen +", "volume_up", "#F5FAFF"),
                ("Luces", "lights", "#FFE35D"), ("Escudos", "shield", "#18DDF2"), ("Motores", "engine", "#39F4D4"),
                ("Tren de aterrizaje", "landing", "#F5FAFF"), ("Combustible", "fuel", "#39F4D4"), ("Radar", "radar", "#18DDF2")
            };
            buttons = sample.Select((item, slot) => new DeckButton(Guid.NewGuid(), slot, item.Label,
                new ButtonArt(slot is 1 or 6 ? "#3E321A" : "#163E5B", "#0D2539", Icon: item.Icon,
                    IconColor: item.Color), null, [], [])).ToArray();
        }
        store.Update(d => d with { Profiles = [profile with { Rows = design ? 3 : 6, Columns = design ? 4 : 8, Gap = 6,
            Rectangular = design,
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
        internal Action<ushort>? AfterUp;
        public bool IsDown(KeyboardKey key) => Held.Contains(key.VirtualKey);
        public bool Send(KeyboardKey stroke, bool up)
        {
            ushort key = stroke.VirtualKey;
            if (!up && key == FailAt) return false;
            Events.Add($"{key} {(up ? "up" : "down")}");
            if (up) { Held.Remove(key); AfterUp?.Invoke(key); }
            else { Held.Add(key); AfterDown?.Invoke(); }
            return true;
        }
    }
}
