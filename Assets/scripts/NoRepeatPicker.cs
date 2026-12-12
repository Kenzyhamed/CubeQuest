using System;

/// <summary>
/// Picks a clip from a bank at random, never the one played last (spec 3b:
/// repetition turns a prompt into wallpaper). Empty slots are skipped.
/// Pure - the random source is passed in - so it is unit-testable
/// (Editor/NoRepeatPickerTests).
/// </summary>
public static class NoRepeatPicker
{
    /// <summary>
    /// An index into a bank of `count` slots whose filled ones are `filled`,
    /// avoiding `last` whenever any other filled slot exists. -1 when the bank
    /// has nothing to play. randomBelow(n) returns 0..n-1.
    /// </summary>
    public static int Pick(int count, Func<int, bool> filled, int last, Func<int, int> randomBelow)
    {
        int candidates = 0, fallback = -1;
        for (int i = 0; i < count; i++)
        {
            if (!filled(i)) continue;
            fallback = i;
            if (i != last) candidates++;
        }

        if (fallback < 0) return -1;      // nothing to play
        if (candidates == 0) return fallback;  // only the last one is filled - repeat it

        int n = randomBelow(candidates);
        for (int i = 0; i < count; i++)
        {
            if (!filled(i) || i == last) continue;
            if (n-- == 0) return i;
        }
        return fallback;   // unreachable
    }
}
