using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WolfDeck;

internal sealed class BoardRuntime(BoardStore store, BoardAssets assets, IntegrationHub? integrations = null)
{
    internal BoardStore Store { get; } = store;
    internal BoardAssets Assets { get; } = assets;
    private readonly ConcurrentDictionary<Guid, DeviceView> devices = new();
    private readonly WindowsActions actions = new(integrations);
    private sealed class DeviceView
    {
        internal readonly object Gate = new();
        internal Guid Profile;
        internal Guid Page;
        internal Guid? ManualProfile;
        internal bool? CabinMode;
        internal long Change;
        internal readonly System.Collections.Generic.HashSet<Guid> Active = [];
        internal View? Sent;
    }
    private sealed record Cell(Guid Id, int Slot, string Label, ButtonArt Art, TileReading? Reading = null,
        CabinWidget? Cabin = null, bool Authorized = false, bool Momentary = false);
    private sealed record ProfileChoice(Guid Id, string Name);
    private sealed record View(string Revision, Guid Profile, Guid Page, string ProfileName, string PageName,
        int Rows, int Columns, int Gap, bool Rectangular, bool Automatic, int PageIndex, int PageCount, bool IsCabin, Cell[] Cells);

    internal async Task<object> Handle(Guid device, string type, JsonElement payload, CancellationToken token)
    {
        var state = devices.GetOrAdd(device, _ => new DeviceView());
        DeckButton button;
        Guid pressedProfile, pressedPage;
        BoardAction[] steps;
        lock (state.Gate)
        {
            if (type == "board.key" && payload.GetProperty("phase").GetString() == "end")
            {
                KeyChord.EndHold(device, payload.GetProperty("touch").GetGuid());
                return new { status = "ok" };
            }
            var (document, revision) = Store.Snapshot();
            var view = Build(device, state, document, revision);
            string clientRev = payload.GetProperty("revision").GetString()!;
            var profile = document.Profiles.First(p => p.Id == view.Profile);
            if (type == "board.select")
            {
                if (clientRev != view.Revision) return new { status = "denied" };
                string value = payload.GetProperty("value").GetString()!;
                string? kind = payload.GetProperty("kind").GetString();
                if (kind == "profile")
                {
                    if (!Guid.TryParseExact(value, "D", out var selected) || !document.Profiles.Any(p => p.Id == selected))
                        return new { status = "denied" };
                    try { Store.SelectProfile(device, selected); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                    { return new { status = "failed" }; }
                    state.ManualProfile = selected;
                    if (state.Profile != selected)
                    {
                        state.Profile = selected;
                        state.Page = Guid.Empty;
                        state.CabinMode = null;
                        state.Active.Clear();
                    }
                }
                else
                {
                    if (kind != "mode" || value is not ("classic" or "cabin")) return new { status = "denied" };
                    bool cabin = value == "cabin";
                    if (!profile.Pages.Any(p => CanShow(p, cabin))) return new { status = "denied" };
                    state.CabinMode = cabin;
                }
                state.Change++;
                return new { status = "ok" };
            }
            if (type == "board.navigate")
            {
                var pages = PagesFor(profile, state.CabinMode);
                int next = view.PageIndex + (payload.GetProperty("direction").GetString() == "previous" ? -1 : 1);
                if (clientRev != view.Revision || next < 0 || next >= pages.Length) return new { status = "denied" };
                state.Page = pages[next].Id;
                state.Change++;
                return new { status = "ok" };
            }
            if (type == "board.get")
            {
                var previous = state.Sent;
                if (clientRev == view.Revision && previous?.Revision == view.Revision &&
                    previous.Cells.SequenceEqual(view.Cells)) return new { status = "unchanged" };
                state.Sent = view;
                bool delta = previous is not null && previous.Revision == clientRev &&
                    previous.Profile == view.Profile && previous.Page == view.Page &&
                    previous.Rows == view.Rows && previous.Columns == view.Columns && previous.Gap == view.Gap &&
                    previous.Rectangular == view.Rectangular && previous.Automatic == view.Automatic && previous.IsCabin == view.IsCabin;
                return new
                {
                    status = "board", view.Revision, view.ProfileName, view.PageName, view.Rows, view.Columns, view.Gap, view.Rectangular,
                    view.Automatic, view.IsCabin, previousPage = view.PageIndex > 0, nextPage = view.PageIndex + 1 < view.PageCount,
                    profileId = view.Profile, profiles = document.Profiles.Select(p => new ProfileChoice(p.Id, p.Name)),
                    canShowClassic = profile.Pages.Any(p => CanShow(p, false)),
                    canShowCabin = profile.Pages.Any(p => CanShow(p, true)),
                    reset = !delta,
                    cells = delta ? view.Cells.Where(c => !previous!.Cells.Contains(c)).ToArray() : view.Cells,
                    removed = delta ? previous!.Cells.Where(c => !view.Cells.Any(n => n.Id == c.Id)).Select(c => c.Id).ToArray() : []
                };
            }

            var target = payload.GetProperty("button").GetGuid();
            var page = profile.Pages.First(p => p.Id == view.Page);
            var configured = ButtonsFor(page, view.IsCabin).FirstOrDefault(b => b.Id == target);
            if (type == "board.key")
            {
                var touch = payload.GetProperty("touch").GetGuid();
                if (clientRev != view.Revision || configured?.MomentaryAction is not { } action)
                {
                    KeyChord.EndHold(device, touch);
                    return new { status = "denied" };
                }
                bool accepted = payload.GetProperty("phase").GetString() == "start"
                    ? actions.StartKeyHold(device, touch, action, token) : KeyChord.RenewHold(device, touch);
                return new { status = accepted ? "ok" : "denied" };
            }
            if (configured is null || clientRev != view.Revision)
                return new { status = "denied" };
            button = configured;
            pressedProfile = view.Profile;
            pressedPage = view.Page;
            bool hold = payload.GetProperty("gesture").GetString() == "hold";
            steps = (hold ? button.Hold : button.Tap).Where(a => !IntegrationSpec.IsDisplay(a.Kind)).ToArray();
            if (!steps.All(button.Allows) ||
                steps.Any(a => a.Kind == "sc_action") && (hold || steps.Length != 1))
                return new { status = "denied" };
        }
        if (steps.Length == 0) return new { status = "ignored" };

        bool ok = await actions.Run(steps, action =>
        {
            lock (state.Gate)
            {
                var document = Store.Snapshot().Document;
                if (action.Kind == "profile" && Guid.TryParse(action.Target, out var profile) &&
                    document.Profiles.Any(p => p.Id == profile))
                {
                    Store.SelectProfile(device, profile);
                    state.ManualProfile = profile;
                    state.CabinMode = null;
                    state.Profile = profile;
                    state.Page = Guid.Empty;
                    state.Active.Clear();
                }
                else if (action.Kind == "page")
                {
                    var current = document.Profiles.FirstOrDefault(p => p.Id == state.Profile);
                    var currentPage = current?.Pages.FirstOrDefault(p => p.Id == state.Page);
                    if (action.Target == "back" && currentPage?.Parent is Guid parent) { state.Page = parent; state.CabinMode = null; }
                    else if (Guid.TryParse(action.Target, out var page) &&
                        current?.Pages.Any(p => p.Id == page) == true) { state.Page = page; state.CabinMode = null; }
                }
                state.Change++;
            }
        }, token).ConfigureAwait(false);
        if (ok && button.ActiveArt is not null && !HasStarAction(button))
        {
            lock (state.Gate)
            {
                var (document, revision) = Store.Snapshot();
                var current = Build(device, state, document, revision);
                if (current.Profile == pressedProfile && current.Page == pressedPage)
                {
                    if (!state.Active.Add(button.Id)) state.Active.Remove(button.Id);
                    state.Change++;
                }
            }
        }
        return new { status = ok ? "ok" : "failed" };
    }

    internal void SelectPage(Guid device, Guid profile, Guid page)
    {
        var document = Store.Snapshot().Document;
        if (!document.Profiles.Any(p => p.Id == profile && p.Pages.Any(q => q.Id == page))) return;
        if (device != Guid.Empty) devices.GetOrAdd(device, _ => new DeviceView());
        foreach (var (id, state) in devices)
        {
            if (device == Guid.Empty ? document.Assignments.Any(a => a.Device == id) : device != id) continue;
            if (document.ProfileFor(id) != profile) continue;
            lock (state.Gate)
            {
                if (state.Profile != profile) state.Active.Clear();
                state.Profile = profile;
                state.Page = page;
                state.CabinMode = null;
                state.Change++;
            }
        }
    }

    private View Build(Guid device, DeviceView state, DeckDocument document, long revision)
    {
        var active = document.Profiles.Any(p => p.ForegroundApp.Length != 0) ? WindowsActions.ForegroundApp() : "";
        var foreground = active.Length == 0 ? null : document.Profiles.FirstOrDefault(p =>
            p.ForegroundApp.Equals(active, StringComparison.OrdinalIgnoreCase));
        var assignment = document.ProfileFor(device);
        if (state.ManualProfile != assignment) state.ManualProfile = null;
        var assigned = document.Profiles.First(p => p.Id == assignment);
        var profile = state.ManualProfile.HasValue ? assigned : foreground ?? assigned;
        if (profile.Id != state.Profile)
        {
            state.Profile = profile.Id;
            state.Page = Guid.Empty;
            state.CabinMode = null;
            state.Active.Clear();
            state.Change++;
        }
        if (state.CabinMode is bool mode && !profile.Pages.Any(p => CanShow(p, mode))) state.CabinMode = null;
        var pages = PagesFor(profile, state.CabinMode);
        var page = pages.FirstOrDefault(p => p.Id == state.Page) ?? pages[0];
        bool cabin = state.CabinMode ?? page.IsCabin;
        state.Page = page.Id;
        return new View($"{revision}:{state.Change}:{page.Id:N}", profile.Id, page.Id, profile.Name, page.Name,
            profile.Automatic || cabin ? 6 : profile.Rows, profile.Automatic || cabin ? 8 : profile.Columns,
            profile.Gap, profile.Rectangular || cabin,
            profile.Automatic || cabin, Array.IndexOf(pages, page), pages.Length, cabin, ButtonsFor(page, cabin).Select(b =>
            {
                var reading = integrations?.Read(b);
                bool active = reading?.Active ?? (!HasStarAction(b) && state.Active.Contains(b.Id));
                var commands = b.Tap.Where(a => !IntegrationSpec.IsDisplay(a.Kind)).ToArray();
                return new Cell(b.Id, b.Slot, b.Label, b.Appearance(active), reading,
                    cabin ? b.Cabin ?? new("command") : null,
                    cabin && commands.Length != 0 && commands.All(b.Allows), b.MomentaryAction is not null);
            }).ToArray());
    }

    private static bool CanShow(DeckPage page, bool cabin) => page.IsCabin == cabin || page.AlternateButtons is not null;

    private static DeckPage[] PagesFor(DeckProfile profile, bool? mode) =>
        mode is bool cabin ? profile.Pages.Where(p => CanShow(p, cabin)).ToArray() : profile.Pages;

    private static DeckButton[] ButtonsFor(DeckPage page, bool cabin) =>
        page.IsCabin == cabin ? page.Buttons : page.AlternateButtons ?? [];

    private static bool HasStarAction(DeckButton button) =>
        button.Tap.Any(a => a.Kind == "sc_action") || button.Hold.Any(a => a.Kind == "sc_action");

    internal string? Find(Guid device, string key)
    {
        if (!devices.TryGetValue(device, out var state)) return null;
        lock (state.Gate)
            return state.Sent?.Cells.Any(cell => cell.Art.Asset == key) == true ? Assets.Find(key) : null;
    }
}
