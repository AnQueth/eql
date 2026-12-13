namespace EqLog.Overlay;

public sealed class DurationRow
{
    public bool Tracked { get; set; } = true;

    public required string Spell
    {
        get; init;
    }

    public required string Learned
    {
        get; init;
    }

    public required int Samples
    {
        get; init;
    }

    public bool HasSamples
    {
        get
        {
            return Samples > 0;
        }
    }

    public string Override { get; set; } = "";

    public string Wiki { get; init; } = "-";
}

public sealed class SpawnRow
{
    public string Wiki { get; init; } = "-";

    public required string Zone
    {
        get; init;
    }

    public required string Mob
    {
        get; init;
    }

    public required int Kills
    {
        get; init;
    }

    public required string LastKilled
    {
        get; init;
    }

    public required string Learned
    {
        get; init;
    }

    public required int Samples
    {
        get; init;
    }

    public bool HasSamples
    {
        get
        {
            return Samples > 0;
        }
    }

    public string Override { get; set; } = "";

    public bool Tracked
    {
        get; set;
    }
}
