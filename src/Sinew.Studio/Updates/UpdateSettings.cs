using System.Globalization;

namespace Sinew.Studio.Updates;

/// <summary>How Studio looks for new versions, kept in settings.json under updates.*.</summary>
internal sealed record UpdateSettings
{
    /// <summary>Check for a new version when Studio starts, at most once a day.</summary>
    public bool Automatic { get; init; } = true;

    /// <summary>Offer pre-releases too (every Studio release before v1.0 is one).</summary>
    public bool PreReleases { get; init; } = true;

    /// <summary>The version the person chose to skip (Ignore); only a newer one is offered.</summary>
    public string? Ignored { get; init; }

    /// <summary>When Studio last looked, in UTC.</summary>
    public DateTimeOffset? LastCheck { get; init; }

    public static UpdateSettings Load() => new()
    {
        Automatic = StudioSettings.Load("updates.automatic") != "false",
        PreReleases = StudioSettings.Load("updates.prereleases") != "false",
        Ignored = StudioSettings.Load("updates.ignored") is { Length: > 0 } ignored ? ignored : null,
        LastCheck = DateTimeOffset.TryParse(StudioSettings.Load("updates.lastCheck"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var last) ? last : null,
    };

    public void Save()
    {
        StudioSettings.Save("updates.automatic", Automatic ? "true" : "false");
        StudioSettings.Save("updates.prereleases", PreReleases ? "true" : "false");
        StudioSettings.Save("updates.ignored", Ignored ?? "");
        StudioSettings.Save("updates.lastCheck", LastCheck?.ToString("O", CultureInfo.InvariantCulture) ?? "");
    }

    /// <summary>Whether an automatic check is due: switched on and not in the last 20 hours.</summary>
    public bool CheckDue(DateTimeOffset now) => Automatic && (LastCheck is not { } last || now - last >= TimeSpan.FromHours(20) || last > now);
}
