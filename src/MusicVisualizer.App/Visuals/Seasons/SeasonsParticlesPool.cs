using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// A fixed-size structure-of-arrays particle pool for <see cref="SeasonsParticles"/>. Live particles are kept
/// packed at indices 0..<see cref="Count"/>-1; removing one moves the last particle into its slot, so updates
/// walk a dense range and nothing is ever allocated after construction. Each particle kind gives the
/// general-purpose fields its own meaning.
/// </summary>
internal sealed class SeasonsParticlesPool
{
    public readonly int Capacity;
    public int Count;

    public readonly float[] X, Y, Vx, Vy;
    /// <summary>Rotation (radians) and its rate.</summary>
    public readonly float[] Rot, Spin;
    /// <summary>Free-running phases (flutter/sway, flip/blink) and their rates.</summary>
    public readonly float[] Phase, Freq, Phase2, Freq2;
    /// <summary>Size in pixels (meaning depends on the kind), and a kind-specific speed (fall speed, wander speed).</summary>
    public readonly float[] Size, Speed;
    /// <summary>Seconds alive, and the lifetime for kinds that expire (fluff).</summary>
    public readonly float[] Age, Life;
    /// <summary>Where a falling particle comes to rest, and seconds since it did (negative while still in the air).</summary>
    public readonly float[] LandY, Landed;
    /// <summary>Extra per-particle state: fireflies' beat flash and its pending delay; Delay = 1 marks a leaf or petal blown in by a beat.</summary>
    public readonly float[] Flash, Delay;
    public readonly SKColor[] Color;
    /// <summary>Kind-specific small integer: snow depth layer, leaf shape, firefly group.</summary>
    public readonly byte[] Tag;

    public SeasonsParticlesPool(int capacity)
    {
        Capacity = capacity;
        X = new float[capacity]; Y = new float[capacity]; Vx = new float[capacity]; Vy = new float[capacity];
        Rot = new float[capacity]; Spin = new float[capacity];
        Phase = new float[capacity]; Freq = new float[capacity]; Phase2 = new float[capacity]; Freq2 = new float[capacity];
        Size = new float[capacity]; Speed = new float[capacity];
        Age = new float[capacity]; Life = new float[capacity];
        LandY = new float[capacity]; Landed = new float[capacity];
        Flash = new float[capacity]; Delay = new float[capacity];
        Color = new SKColor[capacity];
        Tag = new byte[capacity];
    }

    /// <summary>Claims a slot with every field reset, or returns -1 when the pool is full.</summary>
    public int Add()
    {
        if (Count >= Capacity) return -1;
        int i = Count++;
        X[i] = Y[i] = Vx[i] = Vy[i] = Rot[i] = Spin[i] = 0;
        Phase[i] = Freq[i] = Phase2[i] = Freq2[i] = Size[i] = Speed[i] = 0;
        Age[i] = Life[i] = LandY[i] = Flash[i] = Delay[i] = 0;
        Landed[i] = -1;
        Color[i] = SKColors.White;
        Tag[i] = 0;
        return i;
    }

    /// <summary>Removes particle <paramref name="i"/> by moving the last one into its slot. Callers walking the
    /// pool should iterate backwards (or re-visit index i) after a removal.</summary>
    public void RemoveAt(int i)
    {
        int last = --Count;
        if (i == last) return;
        X[i] = X[last]; Y[i] = Y[last]; Vx[i] = Vx[last]; Vy[i] = Vy[last];
        Rot[i] = Rot[last]; Spin[i] = Spin[last];
        Phase[i] = Phase[last]; Freq[i] = Freq[last]; Phase2[i] = Phase2[last]; Freq2[i] = Freq2[last];
        Size[i] = Size[last]; Speed[i] = Speed[last];
        Age[i] = Age[last]; Life[i] = Life[last];
        LandY[i] = LandY[last]; Landed[i] = Landed[last];
        Flash[i] = Flash[last]; Delay[i] = Delay[last];
        Color[i] = Color[last];
        Tag[i] = Tag[last];
    }
}
