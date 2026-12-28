using WolfDeck;

internal static class AdaptiveFixture
{
    internal static readonly int[] Counts = [6, 12, 24, 32, 48];

    internal static BoardStore Create(string directory)
    {
        var board = new BoardStore(directory);
        var profile = BoardStore.NewProfile("WolfDeck", "Inicio");
        var icons = new (string Name, string Label)[]
        {
            ("landing", "Tren de aterrizaje"), ("door_open", "Compuerta abierta"), ("door_closed", "Compuerta cerrada"),
            ("door_locked", "Compuerta bloqueada"), ("door_unlocked", "Compuerta desbloqueada"), ("shield", "Escudos"),
            ("lights", "Luces de nave"), ("engine", "Motores"), ("quantum", "Salto cuántico"), ("target", "Objetivo"),
            ("fuel", "Combustible"), ("radar", "Radar"), ("energy", "Energía"), ("helmet", "Casco")
        };
        var pages = Counts.Select(count => new DeckPage(Guid.NewGuid(), $"QA {count}", null,
            Enumerable.Range(0, count).Select(i =>
            {
                var (icon, label) = icons[i % icons.Length];
                return new DeckButton(Guid.NewGuid(), i, $"{i + 1:00} {label}", new(Icon: icon),
                    null, [], []);
            }).ToArray())).ToArray();
        board.Update(d => d with
        {
            Profiles = [profile with { Automatic = true, Rectangular = true, Rows = 6, Columns = 8, Gap = 8, Pages = pages }]
        });
        return board;
    }

    internal static BoardStore CreateShowcase(string directory, string media)
    {
        var board = new BoardStore(directory);
        var assets = new BoardAssets(System.IO.Path.Combine(directory, "media"));
        var photo = assets.ImportFile(System.IO.Path.Combine(media, "orbita.jpg"));
        var gif = assets.ImportFile(System.IO.Path.Combine(media, "pulso.gif"));
        var video = assets.ImportFile(System.IO.Path.Combine(media, "horizonte.mp4"));
        var profile = BoardStore.NewProfile("WolfDeck", "Escritorio");
        var desktop = new (string Label, string Icon, string? Metric, string? Asset)[]
        {
            ("Explorador", "folder", null, null), ("Navegador", "web", null, null), ("Captura", "camera", null, null),
            ("Procesador", "chip", "cpu", null), ("Gráficos", "gpu", "gpu", null), ("Memoria", "ram", "ram", null)
        };
        var streaming = new (string Label, string Icon, string? Metric, string? Asset)[]
        {
            ("Escena principal", "scene", null, null), ("En directo", "broadcast", null, null),
            ("Grabación", "record", null, null), ("Micrófono", "mic", null, null),
            ("Audio del juego", "volume", null, null), ("Silenciar", "mute", null, null),
            ("Pausa", "pause", null, null), ("Reproducción", "play", null, null),
            ("Pantalla de espera", "scene", null, photo), ("Cortinilla", "layers", null, video),
            ("Alerta", "energy", null, gif), ("Memoria", "ram", "ram", null)
        };
        var space = new (string Label, string Icon, string? Metric, string? Asset)[]
        {
            ("Tren de aterrizaje", "landing", null, null), ("Compuerta abierta", "door_open", null, null),
            ("Compuerta cerrada", "door_closed", null, null), ("Bloquear compuerta", "door_locked", null, null),
            ("Desbloquear compuerta", "door_unlocked", null, null), ("Escudos", "shield", "sc:shields", null),
            ("Luces de nave", "lights", null, null), ("Motores", "engine", null, null),
            ("Salto cuántico", "quantum", null, null), ("Objetivo", "target", null, null),
            ("Combustible", "fuel", "sc:fuel", null), ("Radar", "radar", null, null),
            ("Energía", "energy", null, null), ("Casco", "helmet", null, null), ("Salud", "shield", "sc:health", null),
            ("Puesto de mando", "scene", null, null), ("Vista orbital", "web", null, photo),
            ("Ruta de vuelo", "target", null, video), ("Baliza", "lights", null, gif),
            ("Minería", "mining", null, null), ("Velocidad", "gauge", "sc:speed", null),
            ("Despegue", "rocket", null, null), ("Navegación", "home", null, null), ("Temperatura", "temperature", "temp", null)
        };
        DeckPage Page(string name, (string Label, string Icon, string? Metric, string? Asset)[] items) =>
            new(Guid.NewGuid(), name, null, items.Select((item, index) => new DeckButton(Guid.NewGuid(), index,
                item.Label, new(Asset: item.Asset, Icon: item.Icon), null,
                item.Metric is null ? [] : item.Metric.StartsWith("sc:", StringComparison.Ordinal)
                    ? [new("sc_metric", item.Metric[3..], false)] : [new("monitor", item.Metric, false)], [])).ToArray());
        board.Update(d => d with
        {
            Profiles = [profile with { Automatic = true, Rectangular = true, Gap = 7,
                Pages = [Page("Escritorio", desktop), Page("Streaming", streaming), Page("Star Citizen", space),
                    Page("Control de misión", [.. space, .. desktop, .. streaming.Take(2)]),
                    Page("Centro de control", [.. space, .. streaming, .. desktop, .. desktop])] }]
        });
        return board;
    }
}
