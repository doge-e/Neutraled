using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// Native GMS2 tile flip/rotate bits (P0-7).
///
/// The bit definitions must match <see cref="GameData.FlagsToRotateFlip"/> exactly, otherwise what the editor shows
/// and what the game renders at runtime will differ:
///   bit0 (1) = horizontal mirror, bit1 (2) = vertical mirror, bit2 (4) = 90 deg clockwise.
///
/// Why XOR: all three operations are their own inverse and commute with one another, exactly forming the 8-element group GF(2)^3.
/// So "flip once more" is just XORing the same bit again, and any combination in any order gives the same result (flags=3 means 180 deg,
/// four consecutive 90 deg rotations return to 0) - no transform matrix to maintain, and no out-of-range value can appear.
/// </summary>
public static class TileFlags
{
    /// <summary>Legal bit mask (GMS2 only uses the low 3 bits).</summary>
    public const int Mask = 0b111;

    public const int HorizontalBit = 1;
    public const int VerticalBit = 2;
    public const int Rotate90Bit = 4;

    /// <summary>One flip/rotate action. Shared by the three Inspector buttons and the three Keymap commands.</summary>
    public enum Op
    {
        FlipHorizontal,
        FlipVertical,
        Rotate90,
    }

    /// <summary>The bit for the action (a single mutually exclusive generator).</summary>
    public static int BitOf(Op op) => op switch
    {
        Op.FlipHorizontal => HorizontalBit,
        Op.FlipVertical => VerticalBit,
        Op.Rotate90 => Rotate90Bit,
        _ => 0,
    };

    /// <summary>
    /// Applies one action on top of the existing flags and returns the new flags (kept within the low 3 bits).
    /// For every one of the 8 inputs and 3 actions, applying the same action twice returns to the original value - the self-test asserts this invariant.
    /// </summary>
    public static int Toggle(int flags, Op op) => (flags & Mask) ^ BitOf(op);

    /// <summary>Whether the flags contain a given bit (used by the Inspector to show the current state).</summary>
    public static bool Has(int flags, Op op) => (flags & BitOf(op)) != 0;

    /// <summary>
    /// Human-readable description listing the current bits in Chinese (replaces the old "flip/rotate bits" placeholder text in the property panel).
    /// Describes only the bits actually set, without silently simplifying horizontal+vertical into 180 deg or anything else - the bits are stored as they are.
    /// </summary>
    public static string Describe(int flags)
    {
        int f = flags & Mask;
        if (f == 0) return "No flip";
        var parts = new List<string>(3);
        if ((f & HorizontalBit) != 0) parts.Add("Horizontal flip");
        if ((f & VerticalBit) != 0) parts.Add("Vertical flip");
        if ((f & Rotate90Bit) != 0) parts.Add("Rotate 90° CW");
        string text = string.Join(" + ", parts);
        if (f == (HorizontalBit | VerticalBit)) text += " (equivalent to a 180° rotation)";
        return text;
    }
}
