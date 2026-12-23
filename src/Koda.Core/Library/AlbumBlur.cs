namespace Koda.Core;

// Three small separable box passes approximate a Gaussian at thumbnail scale.
// Clamp edge samples so no transparent fringe appears on wide windows.
public static class AlbumBlur
{
    public static byte[] Apply(byte[] bgra, int side)
    {
        if (side is < 1 or > 512 || bgra.Length != side * side * 4)
            throw new ArgumentException("Expected a square BGRA thumbnail.");
        var output = new byte[bgra.Length];
        var scratch = new byte[bgra.Length];
        var radius = Math.Max(1, side / 36);
        var input = bgra;
        for (int pass = 0; pass < 3; pass++)
        {
            BlurTranspose(input, scratch);
            BlurTranspose(scratch, output);
            input = output;
        }
        return output;

        void BlurTranspose(byte[] src, byte[] dst)
        {
            for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var target = (x * side + y) * 4;
                int b = 0, g = 0, r = 0;
                for (var k = -radius; k <= radius; k++)
                {
                    var offset = (y * side + Math.Clamp(x + k, 0, side - 1)) * 4;
                    b += src[offset];
                    g += src[offset + 1];
                    r += src[offset + 2];
                }
                var size = 2 * radius + 1;
                dst[target] = (byte)((b + radius) / size);
                dst[target + 1] = (byte)((g + radius) / size);
                dst[target + 2] = (byte)((r + radius) / size);
                dst[target + 3] = 255;
            }
        }
    }
}
