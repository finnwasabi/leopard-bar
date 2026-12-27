namespace LeopardBar.Core.Frames;

/// <summary>
/// Keeps every JPEG under a byte budget by adapting the quality. An oversized frame lowers the quality in proportion
/// to the overshoot and asks for a re-encode; small frames let the quality climb back one step at a time.
/// The link moves about 20 MB/s, so 300 KB fits a 60 fps period with margin.
/// </summary>
public sealed class FrameBudget
{
    public FrameBudget(int maxBytes = 300 * 1024, int minQuality = 60, int maxQuality = 92, int startQuality = 88)
    {
        MaxBytes = maxBytes;
        MinQuality = minQuality;
        MaxQuality = maxQuality;
        Quality = Math.Clamp(startQuality, minQuality, maxQuality);
    }

    public int MaxBytes { get; }

    public int MinQuality { get; }

    public int MaxQuality { get; }

    public int Quality { get; private set; }

    /// <summary>
    /// Reports the size of a frame encoded at <see cref="Quality"/>. Returns true when it can be sent; false when it is over
    /// budget and the quality was lowered, so the caller should encode again (unless the quality is already at the floor).
    /// </summary>
    public bool Accept(int size)
    {
        if (size > MaxBytes)
        {
            if (Quality == MinQuality)
            {
                return true;
            }

            // Integer ceiling of (overshoot ratio × quality), so the step does not depend on floating point rounding.
            long overshoot = (long)size - MaxBytes;
            int step = Math.Max(2, (int)((overshoot * Quality + MaxBytes - 1) / MaxBytes));
            Quality = Math.Max(MinQuality, Quality - step);
            return false;
        }

        if (size < MaxBytes * 0.6 && Quality < MaxQuality)
        {
            Quality++;
        }

        return true;
    }
}
