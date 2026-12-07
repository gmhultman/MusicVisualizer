namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// A fixed-size structure-of-arrays pool for things on the glass (drops, beads, splashes), like
/// <see cref="Seasons.SeasonsParticlesPool"/>: live items are packed at 0..<see cref="Count"/>-1 and removing one
/// moves the last into its slot, so nothing is allocated after construction.
/// </summary>
internal sealed class RainDropPool
{
    public readonly int Capacity;
    public int Count;

    public readonly float[] X, Y, R;
    /// <summary>Velocity (pixels per second).</summary>
    public readonly float[] Vx, Vy;
    /// <summary>Seconds left in a stall (a sliding drop catching on the glass).</summary>
    public readonly float[] Stall;
    /// <summary>Distance slid since the drop last left a trail bead.</summary>
    public readonly float[] Trail;
    public readonly float[] Age;
    /// <summary>Lifetime in seconds for things that fade (trail beads, splashes); 0 = lives until wiped.</summary>
    public readonly float[] Life;
    /// <summary>A random number per item (wander phase, sprite choice).</summary>
    public readonly float[] Seed;
    /// <summary>1 while a drop is sliding.</summary>
    public readonly byte[] Slide;

    public RainDropPool(int capacity)
    {
        Capacity = capacity;
        X = new float[capacity]; Y = new float[capacity]; R = new float[capacity];
        Vx = new float[capacity]; Vy = new float[capacity];
        Stall = new float[capacity]; Trail = new float[capacity];
        Age = new float[capacity]; Life = new float[capacity]; Seed = new float[capacity];
        Slide = new byte[capacity];
    }

    /// <summary>Claims a slot with every field reset, or returns -1 when the pool is full.</summary>
    public int Add(float x, float y, float r)
    {
        if (Count >= Capacity) return -1;
        int i = Count++;
        X[i] = x; Y[i] = y; R[i] = r;
        Vx[i] = Vy[i] = Stall[i] = Trail[i] = Age[i] = Life[i] = Seed[i] = 0;
        Slide[i] = 0;
        return i;
    }

    /// <summary>Removes item <paramref name="i"/> by moving the last one into its slot; walk backwards when removing.</summary>
    public void RemoveAt(int i)
    {
        int last = --Count;
        if (i == last) return;
        X[i] = X[last]; Y[i] = Y[last]; R[i] = R[last];
        Vx[i] = Vx[last]; Vy[i] = Vy[last];
        Stall[i] = Stall[last]; Trail[i] = Trail[last];
        Age[i] = Age[last]; Life[i] = Life[last]; Seed[i] = Seed[last];
        Slide[i] = Slide[last];
    }

    public void Clear() => Count = 0;
}
