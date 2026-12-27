using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WolfDeck.Identity;

namespace WolfDeck;

internal sealed class IntegrationHub : IDisposable
{
    private readonly IntegrationCredentials credentials;
    private readonly ObsClient obs = new();
    private readonly StarCitizenClient star = new();
    private readonly HardwareMonitor hardware = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<BoardAction, long> needed = new();
    private readonly ConcurrentDictionary<BoardAction, TileReading> values = new();
    private IntegrationAccess settings;

    internal IntegrationHub(IntegrationCredentials credentials)
    {
        this.credentials = credentials;
        try { settings = credentials.Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        { settings = IntegrationAccess.Default; }
        _ = Task.Run(Run);
    }

    internal IntegrationAccess Settings => Volatile.Read(ref settings);

    internal void Update(IntegrationAccess access)
    {
        credentials.Save(access);
        Volatile.Write(ref settings, access);
        values.Clear();
    }

    internal TileReading? Read(DeckButton button)
    {
        var action = button.Tap.Concat(button.Hold).FirstOrDefault(a => IntegrationSpec.Supports(a.Kind) && a.Kind != "sc_action");
        if (action is null) return null;
        var key = action with { Approved = null };
        if (lifetime.IsCancellationRequested || needed.Count >= 128 && !needed.ContainsKey(key))
            return TileReading.Missing;
        needed[key] = Environment.TickCount64;
        if (wake.CurrentCount == 0)
            try { wake.Release(); } catch (SemaphoreFullException) { }
        return values.GetValueOrDefault(key, TileReading.Missing);
    }

    internal async Task<bool> Execute(BoardAction action, CancellationToken token)
    {
        if (lifetime.IsCancellationRequested) return false;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        var access = Settings;
        if (IntegrationSpec.IsObs(action.Kind)) return await obs.Execute(action, access, cancel.Token);
        if (IntegrationSpec.IsMixer(action.Kind)) return AudioMixer.Execute(action.Kind, action.Target);
        if (action.Kind == "sc_action") return await star.Trigger(action.Target, access.StarPassphrase, cancel.Token);
        return false;
    }

    internal Task<(string Name, string Category)[]> StarActions(CancellationToken token) =>
        star.Actions(Settings.StarPassphrase, token);

    private async Task Run()
    {
        var token = lifetime.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var now = Environment.TickCount64;
                foreach (var demand in needed)
                {
                    if (now - demand.Value <= 7000 || !needed.TryRemove(demand)) continue;
                    values.TryRemove(demand.Key, out _);
                }
                var keys = needed.Keys.Take(128).ToArray();
                if (keys.Length == 0) { await wake.WaitAsync(token); continue; }
                var access = Settings;
                var obsKeys = keys.Where(a => IntegrationSpec.IsObs(a.Kind)).ToArray();
                var obsTask = obsKeys.Length == 0 ? null : obs.Sample(obsKeys, access, token);
                var monitorKeys = keys.Where(a => a.Kind == "monitor").ToArray();
                var starTask = keys.Any(a => a.Kind is "sc_metric" or "sc_action" || a.Kind == "monitor" && a.Target == "fps")
                    ? star.Sample(access.StarPassphrase, token) : null;
                var mixer = keys.Any(a => IntegrationSpec.IsMixer(a.Kind)) ? AudioMixer.Read() : [];
                var metrics = monitorKeys.Length == 0 ? [] : hardware.Sample(
                    monitorKeys.Any(a => a.Target == "gpu"), monitorKeys.Any(a => a.Target == "temp"));
                foreach (var key in keys.Where(a => IntegrationSpec.IsMixer(a.Kind) || a.Kind == "monitor" && a.Target != "fps"))
                {
                    var app = key.Kind == "monitor" ? null : mixer.FirstOrDefault(s =>
                        s.Path.Equals(key.Target, StringComparison.OrdinalIgnoreCase));
                    values[key] = key.Kind == "monitor" ? metrics.GetValueOrDefault(key.Target, TileReading.Missing) :
                        app is null ? TileReading.Missing : TileReading.Number(app.Level * 100, "%", !app.Muted);
                }
                if (starTask is not null)
                {
                    Dictionary<string, TileReading> reading;
                    try { reading = await starTask; }
                    catch (InvalidDataException) { reading = []; }
                    if (ReferenceEquals(access, Settings))
                    {
                        foreach (var key in keys.Where(a => IntegrationSpec.IsStar(a.Kind) || a.Kind == "monitor" && a.Target == "fps"))
                            values[key] = key.Kind == "sc_action" ? TileReading.Missing : reading.GetValueOrDefault(key.Target, TileReading.Missing);
                    }
                }
                if (obsTask is not null)
                {
                    var reading = await obsTask;
                    if (ReferenceEquals(access, Settings))
                        foreach (var key in obsKeys) values[key] = reading.GetValueOrDefault(key, TileReading.Missing);
                }
                await Task.Delay(TimeSpan.FromMilliseconds(1100), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { obs.Dispose(); star.Dispose(); hardware.Dispose(); }
    }

    public void Dispose() => lifetime.Cancel();
}
