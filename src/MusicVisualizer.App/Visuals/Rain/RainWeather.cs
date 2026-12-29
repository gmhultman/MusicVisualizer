namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// The weather state of the Rain scene, with no drawing: how hard it rains, and when lightning strikes and the
/// thunder follows. Lightning comes on strong beats in loud passages, at most once every 8-14 seconds, plus a
/// rare "ambient" strike in a long downpour without one.
/// </summary>
internal sealed class RainWeather
{
    public const float MinIntensity = 0.08f;
    public const float MinCooldown = 8f;

    /// <summary>Rain intensity, <see cref="MinIntensity"/> (drizzle) .. 1 (downpour).</summary>
    public float Intensity { get; private set; } = MinIntensity;

    /// <summary>Brightness of the lightning flash, 0..1 (a double flicker that fades).</summary>
    public float Flash { get; private set; }

    /// <summary>Where the bolt comes down, 0..1 across the window, and a seed for its shape.</summary>
    public float BoltX { get; private set; }
    public int BoltSeed { get; private set; }

    /// <summary>The thunder rumble, 0..1; shakes the drops on the glass.</summary>
    public float ThunderShake { get; private set; }

    /// <summary>True for the one frame the thunder starts (knocks heavy drops loose).</summary>
    public bool ThunderJolt { get; private set; }

    /// <summary>How many strikes so far (for tests).</summary>
    public int Strikes { get; private set; }

    private float _cooldown = 3f; // no lightning in the first few seconds
    private float _sinceStrike;
    private float _flashT = -1, _thunderIn = -1, _thunderT = -1, _thunderAmp;

    /// <param name="loudNorm">Loudness relative to the song's recent peak, 0..1.</param>
    /// <param name="level">Absolute smoothed loudness, 0..1 (silence keeps the rain at a drizzle).</param>
    public void Update(float dt, bool beat, float beatStrength, float loudNorm, float level, Random rng)
    {
        // Intensity: relative loudness, but only once there is real sound.
        float gate = Math.Clamp((level - 0.01f) / 0.07f, 0f, 1f);
        float target = MinIntensity + (1 - MinIntensity) * MathF.Pow(loudNorm, 1.2f) * gate;
        Intensity += (target - Intensity) * (1 - MathF.Exp(-dt / 1.2f));

        _cooldown -= dt;
        _sinceStrike += dt;
        bool strike = beat && beatStrength > 0.65f && loudNorm > 0.55f && gate > 0.5f;
        bool ambient = _sinceStrike > 60f && Intensity > 0.6f;
        if ((strike || ambient) && _cooldown <= 0) Strike(rng);

        UpdateFlash(dt);
        UpdateThunder(dt);
    }

    /// <summary>Flash: up in 40 ms, dip, a second flicker at 160 ms, then a slow fade.</summary>
    private void UpdateFlash(float dt)
    {
        if (_flashT < 0) return;
        _flashT += dt;
        float t = _flashT;
        Flash = t switch
        {
            < 0.04f => t / 0.04f,
            < 0.09f => 1f - 0.7f * (t - 0.04f) / 0.05f,
            < 0.16f => 0.3f + 0.6f * (t - 0.09f) / 0.07f,
            _ => 0.9f * MathF.Exp(-(t - 0.16f) / 0.35f),
        };
        if (t > 0.16f && Flash < 0.005f) { Flash = 0; _flashT = -1; }
    }

    /// <summary>Thunder follows the flash after a short delay.</summary>
    private void UpdateThunder(float dt)
    {
        ThunderJolt = false;
        if (_thunderIn >= 0)
        {
            _thunderIn -= dt;
            if (_thunderIn < 0) { _thunderT = 0; ThunderJolt = true; }
        }
        if (_thunderT >= 0)
        {
            _thunderT += dt;
            float t = _thunderT;
            ThunderShake = _thunderAmp * (t < 0.15f ? t / 0.15f : MathF.Exp(-(t - 0.15f) / 0.45f));
            if (t > 1.6f) { ThunderShake = 0; _thunderT = -1; }
        }
    }

    /// <summary>Lightning now, whatever the music (for the preview tool).</summary>
    public void ForceStrike(Random rng) => Strike(rng);

    private void Strike(Random rng)
    {
        Strikes++;
        _cooldown = MinCooldown + (float)rng.NextDouble() * 6f;
        _sinceStrike = 0;
        _flashT = 0;
        _thunderIn = 0.5f + (float)rng.NextDouble() * 1.1f;
        _thunderAmp = 0.6f + 0.4f * (float)rng.NextDouble();
        BoltX = 0.15f + 0.7f * (float)rng.NextDouble();
        BoltSeed = rng.Next();
    }
}
