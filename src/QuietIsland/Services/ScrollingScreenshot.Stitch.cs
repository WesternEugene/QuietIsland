namespace QuietIsland.Services;

internal static partial class ScrollingScreenshot
{
    private const int MinimumOverlap = 20;

    internal enum MatchKind { Unchanged, NoMatch, Overlap }

    internal readonly record struct FrameMatch(MatchKind Kind, int PreviousEnd = 0, int CurrentStart = 0);

    internal static FrameMatch MatchFrames(ReadOnlySpan<int> previous, ReadOnlySpan<int> current,
        int width, int height, int previousFrameStart = 0, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var maximumShift = height - MinimumOverlap;
        if (maximumShift < 1) return new(MatchKind.NoMatch);

        var bandCount = Math.Clamp(width / 24, 1, 8);
        var previousRows = new ulong[height * bandCount];
        var currentRows = new ulong[previousRows.Length];
        var votes = new int[maximumShift + 1];
        var next = new int[height];
        var rowsByFingerprint = new Dictionary<ulong, (int First, int Count)>(height);
        var differences = 0;
        var margin = width / 32;
        for (var band = 0; band < bandCount; band++)
        {
            token.ThrowIfCancellationRequested();
            var left = margin + band * (width - 2 * margin) / bandCount;
            var right = margin + (band + 1) * (width - 2 * margin) / bandCount;
            var sampleStep = Math.Max(1, (right - left) / 40);
            var oldBand = previousRows.AsSpan(band * height, height);
            var newBand = currentRows.AsSpan(band * height, height);
            rowsByFingerprint.Clear();
            for (var row = 0; row < height; row++)
            {
                var fingerprint = Fingerprint(previous.Slice(row * width + left, right - left), sampleStep);
                oldBand[row] = fingerprint;
                newBand[row] = Fingerprint(current.Slice(row * width + left, right - left), sampleStep);
                if (rowsByFingerprint.TryGetValue(fingerprint, out var matches))
                {
                    next[row] = matches.First;
                    rowsByFingerprint[fingerprint] = (row, matches.Count + 1);
                }
                else
                {
                    next[row] = -1;
                    rowsByFingerprint.Add(fingerprint, (row, 1));
                }
            }

            for (var row = 0; row < height; row++)
            {
                var fingerprint = newBand[row];
                // A fixed band has the same fingerprint before the shift and cannot vote.
                if (fingerprint == oldBand[row]) continue;
                differences++;
                if (!rowsByFingerprint.TryGetValue(fingerprint, out var matches) || matches.Count > 12) continue;
                for (var oldRow = matches.First; oldRow > row; oldRow = next[oldRow])
                {
                    var shift = oldRow - row;
                    if (shift <= maximumShift && newBand[oldRow] != fingerprint)
                        votes[shift] += 12 / matches.Count;
                }
            }
        }

        var bestShift = 0;
        for (var shift = 1; shift <= maximumShift; shift++)
        {
            if (votes[shift] > votes[bestShift]) bestShift = shift;
        }

        var strongestVotes = votes[bestShift];
        if (strongestVotes < 36)
            return new(differences <= Math.Max(4, previousRows.Length / 60) ? MatchKind.Unchanged : MatchKind.NoMatch);

        for (var shift = 1; shift <= maximumShift; shift++)
        {
            if (shift == bestShift || votes[shift] * 5 < strongestVotes * 3) continue;
            // Compare vote density as well as total support so repeated rows favor neither shift.
            if ((long)votes[shift] * (height - bestShift) * 10 >= (long)strongestVotes * (height - shift) * 9)
                return new(MatchKind.NoMatch);
        }

        return FindSeam(previousRows, currentRows, height, bandCount, bestShift, previousFrameStart);
    }

    private static ulong Fingerprint(ReadOnlySpan<int> pixels, int step)
    {
        const ulong offset = 14695981039346656037;
        const ulong prime = 1099511628211;
        var hash = offset;
        for (var x = 0; x < pixels.Length; x += step)
        {
            // Ignore the unused alpha byte and small rasterization differences.
            hash = unchecked((hash ^ (uint)(pixels[x] & 0x00F8F8F8)) * prime);
        }
        return hash;
    }

    private static FrameMatch FindSeam(ulong[] previous, ulong[] current, int height, int bandCount,
        int shift, int previousFrameStart)
    {
        var overlap = height - shift;
        var agreeingBands = new int[overlap];
        var movedRows = new bool[overlap];
        var movingBands = 0;
        for (var band = 0; band < bandCount; band++)
        {
            var oldBand = previous.AsSpan(band * height, height);
            var newBand = current.AsSpan(band * height, height);
            var moved = 0;
            for (var row = 0; row < overlap; row++)
            {
                if (AgreesWithShift(oldBand, newBand, row, shift)) moved++;
            }
            if (moved < 3) continue;

            movingBands++;
            for (var row = 0; row < overlap; row++)
            {
                if (oldBand[row + shift] != newBand[row]) continue;
                agreeingBands[row]++;
                if (AgreesWithShift(oldBand, newBand, row, shift)) movedRows[row] = true;
            }
        }

        if (movingBands == 0) return new(MatchKind.NoMatch);
        var agreeingRows = new int[overlap + 1];
        var firstMoved = overlap;
        var lastMoved = -1;
        for (var row = 0; row < overlap; row++)
        {
            var agrees = agreeingBands[row] * 3 >= movingBands * 2;
            agreeingRows[row + 1] = agreeingRows[row] + (agrees ? 1 : 0);
            if (!agrees || !movedRows[row]) continue;
            firstMoved = Math.Min(firstMoved, row);
            lastMoved = row;
        }

        var span = lastMoved - firstMoved + 1;
        if (span < 6 || (agreeingRows[lastMoved + 1] - agreeingRows[firstMoved]) * 4 < span * 3)
            return new(MatchKind.NoMatch);

        var minimumSeam = Math.Max(1, Math.Max(firstMoved, previousFrameStart - shift));
        var maximumSeam = Math.Min(overlap - 1, lastMoved + 1);
        if (minimumSeam > maximumSeam) return new(MatchKind.NoMatch);

        // Splice inside stable moving content, before the old footer and after the new header.
        var preferredSeam = Math.Clamp((firstMoved + lastMoved + 1) / 2, minimumSeam, maximumSeam);
        var seam = -1;
        for (var row = minimumSeam; row <= maximumSeam; row++)
        {
            if (seam >= 0 && Math.Abs(row - preferredSeam) >= Math.Abs(seam - preferredSeam)) continue;
            if (agreeingRows[row + 1] - agreeingRows[row - 1] != 2) continue;
            var left = Math.Max(firstMoved, row - 10);
            var right = Math.Min(lastMoved + 1, row + 10);
            if ((agreeingRows[right] - agreeingRows[left]) * 5 >= (right - left) * 4) seam = row;
        }

        return seam >= 0 ? new(MatchKind.Overlap, seam + shift, seam) : new(MatchKind.NoMatch);
    }

    private static bool AgreesWithShift(ReadOnlySpan<ulong> previous, ReadOnlySpan<ulong> current, int row, int shift)
    {
        var fingerprint = current[row];
        return fingerprint == previous[row + shift] && fingerprint != previous[row] && fingerprint != current[row + shift];
    }
}
