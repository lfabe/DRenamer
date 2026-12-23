using Microsoft.ML.OnnxRuntime.Tensors;

namespace DrawingRenamer.Tests;

public sealed class PpOcrScoreBufferTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecoderReceivesTheSameFloatsInTheSameOrderAsPreviously(bool reverseStride)
    {
        // A sliced buffer, ties, signed zero, a noncanonical NaN and a one-ULP difference.
        float[] backing = [17f, 0f, -0f, .5f, .5f, float.BitIncrement(.5f),
            BitConverter.Int32BitsToSingle(0x7FC00017), 23f];
        var tensor = new DenseTensor<float>(backing.AsMemory(1, 6), [1, 2, 3], reverseStride);
        float[] original = tensor.ToArray();
        var scores = PpOcrReader.BorrowScores(tensor);

        Assert.Equal(original.Length, scores.Length);
        for (int i = 0; i < original.Length; i++)
            Assert.Equal(BitConverter.SingleToInt32Bits(original[i]), BitConverter.SingleToInt32Bits(scores[i]));
    }

    [Fact]
    public void StandardModelOutputIsViewedWithoutCopyingAProbabilityMatrix()
    {
        var tensor = new DenseTensor<float>([1, 80, 519]);
        var scores = PpOcrReader.BorrowScores(tensor);
        tensor.Buffer.Span[^1] = .75f;

        Assert.Equal(tensor.Length, (long)scores.Length);
        Assert.Equal(.75f, scores[^1]); // A flattened copy would still contain the original zero.
    }
}
