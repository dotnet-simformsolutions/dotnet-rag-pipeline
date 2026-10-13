namespace RagPoc.Core.Text;

/// <summary>
/// Optimal-string-alignment distance (Levenshtein plus swapped neighbours): the number of single-character
/// insertions, deletions, substitutions or transpositions that turn one word into another.
/// "laptp" → "laptop" = 1, "polciy" → "policy" = 1.
/// </summary>
public static class EditDistance
{
    /// <summary>Computes the distance, giving up early (returning <paramref name="maxDistance"/> + 1) once it is certain to exceed it.</summary>
    public static int Compute(string source, string target, int maxDistance = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDistance);

        var tooFar = maxDistance == int.MaxValue ? int.MaxValue : maxDistance + 1;
        if (Math.Abs(source.Length - target.Length) > maxDistance)
        {
            return tooFar;
        }

        var previousPrevious = new int[target.Length + 1];
        var previous = new int[target.Length + 1];
        var current = new int[target.Length + 1];
        for (var j = 0; j <= target.Length; j++)
        {
            previous[j] = j;
        }

        var previousRowMinimum = 0;
        for (var i = 1; i <= source.Length; i++)
        {
            current[0] = i;
            var rowMinimum = current[0];

            for (var j = 1; j <= target.Length; j++)
            {
                var cost = source[i - 1] == target[j - 1] ? 0 : 1;
                var value = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);

                if (i > 1 && j > 1 && source[i - 1] == target[j - 2] && source[i - 2] == target[j - 1])
                {
                    value = Math.Min(value, previousPrevious[j - 2] + 1);
                }

                current[j] = value;
                rowMinimum = Math.Min(rowMinimum, value);
            }

            // A transposition can reach back two rows, so stop only when two consecutive rows are out of range.
            if (rowMinimum > maxDistance && previousRowMinimum > maxDistance)
            {
                return tooFar;
            }

            previousRowMinimum = rowMinimum;
            (previousPrevious, previous, current) = (previous, current, previousPrevious);
        }

        return Math.Min(previous[target.Length], tooFar);
    }
}
