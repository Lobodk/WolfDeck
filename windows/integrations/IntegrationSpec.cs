using System.Text.Json.Serialization;

namespace WolfDeck;

internal sealed record TileReading(bool Available, double? Value = null, string Unit = "", bool? Active = null,
    string? Status = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VehicleName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VehicleManufacturer = null)
{
    internal static TileReading Missing { get; } = new(false);
    internal static TileReading State(bool active) => new(true, Active: active);
    internal static TileReading Number(double value, string unit, bool? active = null) =>
        double.IsFinite(value) ? new(true, System.Math.Round(value, 1), unit, active) : Missing;
}

internal static class IntegrationSpec
{
    internal static bool IsObs(string kind) => kind is "obs_scene" or "obs_record_start" or "obs_record_stop" or
        "obs_stream_start" or "obs_stream_stop" or "obs_mic" or "obs_audio" or "obs_source";

    internal static bool IsMixer(string kind) => kind is "mix_up" or "mix_down" or "mix_mute";
    internal static bool IsStar(string kind) => kind is "sc_metric" or "sc_action";
    internal static bool Supports(string kind) => IsObs(kind) || IsMixer(kind) || IsStar(kind) || kind == "monitor";
    internal static bool IsDisplay(string kind) => kind is "monitor" or "sc_metric";
}
