using Avalonia.Animation.Easings;
using System;

namespace DrTinyPaws.Motion;

/// <summary>
/// Material 3 Expressive spring easing based on a critically/under-damped harmonic oscillator.
/// Spatial springs (damping &lt; 1.0) produce natural overshoot; effects springs (damping = 1.0) never overshoot.
/// </summary>
public sealed class M3SpringEasing : Easing
{
    public double Damping { get; set; } = 0.8;
    public double Stiffness { get; set; } = 380.0;

    /// <summary>
    /// Normalized duration scale for evaluating the spring response over t in [0, 1].
    /// </summary>
    public double ResponseSeconds { get; set; } = 0.45;

    public static M3SpringEasing ExpressiveDefaultSpatial { get; } = new() { Damping = 0.8, Stiffness = 380, ResponseSeconds = 0.45 };
    public static M3SpringEasing ExpressiveFastSpatial { get; } = new() { Damping = 0.6, Stiffness = 800, ResponseSeconds = 0.35 };
    public static M3SpringEasing ExpressiveSlowSpatial { get; } = new() { Damping = 0.8, Stiffness = 200, ResponseSeconds = 0.60 };

    public static M3SpringEasing EffectsDefault { get; } = new() { Damping = 1.0, Stiffness = 1600, ResponseSeconds = 0.25 };
    public static M3SpringEasing EffectsFast { get; } = new() { Damping = 1.0, Stiffness = 3800, ResponseSeconds = 0.15 };
    public static M3SpringEasing EffectsSlow { get; } = new() { Damping = 1.0, Stiffness = 800, ResponseSeconds = 0.35 };

    public override double Ease(double progress)
    {
        if (progress <= 0) return 0;
        if (progress >= 1) return 1;

        var t = progress * ResponseSeconds;
        var omega0 = Math.Sqrt(Stiffness);
        var zeta = Math.Max(0.01, Damping);

        double displacement;
        if (zeta < 1.0)
        {
            var omegaD = omega0 * Math.Sqrt(1.0 - zeta * zeta);
            var decay = Math.Exp(-zeta * omega0 * t);
            displacement = decay * (Math.Cos(omegaD * t) + (zeta * omega0 / omegaD) * Math.Sin(omegaD * t));
        }
        else
        {
            // Critically damped (damping == 1.0): no overshoot
            var decay = Math.Exp(-omega0 * t);
            displacement = decay * (1.0 + omega0 * t);
        }

        // Smoothly blend the tail to 1.0 near progress = 1 so transitions settle cleanly
        var raw = 1.0 - displacement;
        if (progress > 0.9)
        {
            var tail = (progress - 0.9) / 0.1;
            raw = raw * (1.0 - tail) + tail;
        }

        return raw;
    }
}

