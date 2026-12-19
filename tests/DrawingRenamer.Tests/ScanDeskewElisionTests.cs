namespace DrawingRenamer.Tests;

public sealed class ScanDeskewElisionTests
{
    private const int Samples = 72;

    [Theory]
    [InlineData(47, 0)]
    [InlineData(48, 240)]
    [InlineData(49, 245)]
    public void SkipsOnlyWhenTheHitThresholdIsUnreachable(int hits, int score)
    {
        var ink = new byte[Samples];
        // All the blank points are first, so a premature exit loses a qualifying row.
        ink.AsSpan(Samples - hits).Fill(1);
        Assert.Equal(score, ScanDeskew.BestRule(ink, new int[Samples], 1, 0, 0));
    }

    [Fact]
    public void EarlyRejectionMatchesExhaustiveScoringWithOffsets()
    {
        const int depth = 160;
        var ink = new byte[Samples * depth];
        var offsets = new int[Samples];
        var random = new Random(0x1161);
        for (var density = 0; density <= 100; density += 5)
        for (var trial = 0; trial < 8; trial++)
        {
            for (var index = 0; index < ink.Length; index++)
                ink[index] = random.Next(100) < density ? (byte)random.Next(1, 6) : (byte)0;
            for (var index = 0; index < offsets.Length; index++)
                offsets[index] = (int)Math.Round((index - (Samples - 1) / 2d) * (trial - 4) * .16);

            var expected = new int[depth];
            for (var row = 0; row < depth; row++)
            {
                var hits = 0;
                var strength = 0;
                for (var i = 0; i < Samples; i++)
                {
                    var sample = row + offsets[i];
                    if ((uint)sample >= depth || ink[sample * Samples + i] == 0) continue;
                    hits++;
                    strength += ink[sample * Samples + i];
                }
                if (hits >= 48) expected[row] = 4 * hits + strength;
                Assert.Equal(expected[row], ScanDeskew.BestRule(ink, offsets, depth, row, row));
            }
            Assert.Equal(expected.Max(), ScanDeskew.BestRule(ink, offsets, depth, 0, depth - 1));
        }
    }
}
