namespace DrawingRenamer;

internal static class ScanDeskew
{
    private const int Samples = 72;
    private const int MaxStep = 120;
    private const double SlopeStep = .0005;

    internal static (double Slope, bool IsEstimated)? FindFrameSlope(Raster raster, double width, double height, CancellationToken token)
    {
        var horizontal = EdgeVotes(raster, vertical: false, token);
        var vertical = EdgeVotes(raster, vertical: true, token);
        var scores = horizontal.Zip(vertical, (h, v) =>
            h.Rules == 2 || h.Rules == 1 && v.Rules > 0 ? 2 * h.Score + v.Score : 0).ToArray();
        var tried = new List<int>();
        var fallback = new List<double>();
        foreach (var step in Enumerable.Range(0, scores.Length).Where(i => scores[i] > 0)
            .OrderByDescending(i => scores[i]))
        {
            if (tried.Any(previous => Math.Abs(previous - step) <= 6)) continue;
            tried.Add(step);
            var from = Math.Max(0, step - 12);
            var to = Math.Min(scores.Length - 1, step + 12);
            var nearby = Enumerable.Range(from, to - from + 1)
                .Where(i => scores[i] >= scores[step] - 4).ToArray();
            if (nearby[^1] - nearby[0] > 12) continue;
            var slope = (nearby.Average() - MaxStep) * SlopeStep;
            if (horizontal[step].Rules == 2 && vertical[step].Rules == 2) fallback.Add(slope);
            var alignment = new PageAlignment(-Math.Atan(slope) * 180 / Math.PI, 1);
            var leveled = PageCrop.Resample(raster, Area.Full, raster.Width, raster.Height, alignment, token);
            for (var turn = 0; turn < 4; turn++)
            {
                var (w, h) = (turn & 1) == 0 ? (width, height) : (height, width);
                if (DrawingFrameCrop.Find(leveled.Orient(turn), w, h, turn, null, token, checkContent: false) is not null)
                    return (slope, false);
            }
        }
        double? reducedSlope = null;
        foreach (var slope in fallback)
        {
            var alignment = new PageAlignment(-Math.Atan(slope) * 180 / Math.PI, 1);
            var leveled = PageCrop.Resample(raster, Area.Full, raster.Width, raster.Height, alignment, token);
            for (var turn = 0; turn < 4; turn++)
            {
                var (w, h) = (turn & 1) == 0 ? (width, height) : (height, width);
                var upright = leveled.Orient(turn);
                if (DrawingFrameCrop.SupportsAlignment(upright, w, h, token)) return (slope, true);
                // A reduced scan has narrower margins than the PDF size predicts. Keep this
                // estimate for crop review only, after exhausting the original alignment checks.
                if (reducedSlope is null && DrawingFrameCrop.Find(upright, w, h, turn, null, token)?.FormatInferred == true)
                    reducedSlope = slope;
            }
        }
        return reducedSlope is { } reduced ? (reduced, true) : null;
    }

    private static (int Rules, int Score)[] EdgeVotes(Raster raster, bool vertical, CancellationToken token)
    {
        var (length, depth) = vertical ? (raster.Height, raster.Width) : (raster.Width, raster.Height);
        var votes = new (int Rules, int Score)[2 * MaxStep + 1];
        if (Math.Min(length, depth) < 160) return votes;

        // Standard drawing borders can be only 5 mm from the paper edge.
        var start = Math.Max(3, depth / 150);
        var end = depth / 6;
        var offsets = new int[Samples];
        var positions = Enumerable.Range(0, Samples)
            .Select(i => (int)Math.Round(length * (.14 + .72 * i / (Samples - 1)))).ToArray();
        var ink = new byte[depth * Samples];
        var stride = vertical ? 4 : 4 * raster.Width;
        for (var y = 4; y < depth - 4; y++)
        for (var i = 0; i < Samples; i++)
        {
            var pixel = vertical ? 4 * (y + raster.Width * positions[i]) : 4 * (positions[i] + raster.Width * y);
            // A faded rule is still darker than the paper on both sides. Scanner shadows often have only one edge.
            var contrast = Math.Min(Light(pixel - 4 * stride), Light(pixel + 4 * stride)) - Light(pixel);
            ink[y * Samples + i] = contrast >= 24 ? (byte)Math.Clamp(contrast / 40, 1, 5) : (byte)0;
        }

        for (var step = -MaxStep; step <= MaxStep; step++)
        {
            token.ThrowIfCancellationRequested();
            var slope = step * SlopeStep * (vertical ? -1 : 1);
            for (var i = 0; i < Samples; i++)
                offsets[i] = (int)Math.Round(slope * (positions[i] - length / 2d));
            var first = BestRule(ink, offsets, depth, start, end);
            var last = BestRule(ink, offsets, depth, depth - end, depth - start);
            votes[step + MaxStep] = ((first > 0 ? 1 : 0) + (last > 0 ? 1 : 0), first + last);
        }
        return votes;

        int Light(int p) => raster.Pixels[p] + raster.Pixels[p + 1] + raster.Pixels[p + 2];
    }

    internal static int BestRule(ReadOnlySpan<byte> ink, ReadOnlySpan<int> offsets, int depth, int from, int to)
    {
        const int requiredHits = Samples * 2 / 3;
        var best = 0;
        for (var y = from; y <= to; y++)
        {
            var hits = 0;
            var misses = 0;
            var strength = 0;
            for (var i = 0; i < Samples; i++)
            {
                var sample = y + offsets[i];
                var value = (uint)sample < (uint)depth ? ink[sample * Samples + i] : 0;
                if (value == 0)
                {
                    // There are now too few untested points for this row to qualify.
                    if (++misses > Samples - requiredHits) break;
                    continue;
                }
                hits++;
                strength += value;
            }
            if (hits >= requiredHits) best = Math.Max(best, 4 * hits + strength);
        }
        return best;
    }
}
