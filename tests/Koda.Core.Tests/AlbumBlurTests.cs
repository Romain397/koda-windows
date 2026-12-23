namespace Koda.Core.Tests;

public class AlbumBlurTests
{
    [Fact]
    public void FlatCoverPreservesItsColorRightUpToTheEdges()
    {
        var source = Enumerable.Range(0, 80 * 80).SelectMany(_ => new byte[] { 221, 100, 8, 255 }).ToArray();
        var copy = source.ToArray();
        var result = AlbumBlur.Apply(source, 80);
        Assert.Equal(copy, result);
        Assert.Equal(copy, source);
        Assert.NotSame(source, result);
    }

    [Fact]
    public void SoftensAnEdgeLocallyWithoutChangingColorChannels()
    {
        var source = new byte[80 * 80 * 4];
        for (int i = 0; i < 80 * 80; i++)
            source[i * 4] = i % 80 < 40 ? (byte)255 : (byte)0;
        var result = AlbumBlur.Apply(source, 80);
        Assert.Equal(255, result[0]);
        Assert.InRange(result[39 * 4], 128, 254);
        Assert.InRange(result[40 * 4], 1, 127);
        Assert.Equal(0, result[79 * 4]);
        Assert.Equal(0, result[39 * 4 + 2]);
        Assert.Equal(255, result[^1]);
        Assert.Throws<ArgumentException>(() => AlbumBlur.Apply(source, 4096));
    }
}
