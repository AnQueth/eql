using EqLog.Core.Triggers;

namespace EqLog.Overlay;

internal static class AlertTriggerPresets
{
    public static AlertTrigger FeignDeathFailed()
    {
        return new AlertTrigger
        {
            Name = "Feign Death failed",
            Pattern = @"^{C} has fallen to the ground\.$",
            Text = "FEIGN DEATH FAILED!",
            Seconds = 10,
            Sound = true,
            Effect = AlertEffect.Bounce,
        };
    }

    public static AlertTrigger FeignDeathBroken()
    {
        return new AlertTrigger
        {
            Name = "Feign Death broken",
            Pattern = @"^You are no longer feigning death, because (.+)\.$",
            Text = "Feign broken: $1",
            Color = "Orange",
        };
    }

    public static AlertTrigger Dirge()
    {
        return new AlertTrigger
        {
            Name = "DDD",
            Pattern = @"^You hit .+ for \d+ points of magic damage by Denon's Desperate Dirge.*\.(?: \(Critical\))?$",
            Text = "DDD!",
            Seconds = 5,
            DelaySeconds = 15,
            Color = "#915CFC",
            Effect = AlertEffect.Wobble,
        };
    }

    public static AlertTrigger Stun()
    {
        return new AlertTrigger
        {
            Name = "Stunned",
            Pattern = @"^You are stunned!$",
            EndPattern = @"^You are no longer stunned\.$",
            Text = "STUNNED!",
            Sound = true,
            Effect = AlertEffect.Pulse,
            CooldownSeconds = 0,
        };
    }
}
