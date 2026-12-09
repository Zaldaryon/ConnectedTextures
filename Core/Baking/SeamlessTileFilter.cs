using System;

namespace ConnectedTextures.Core.Baking;

/// <summary>
/// Makes a tileable bitmap seamless using periodic-plus-smooth decomposition (Moisan 2011):
/// removes only the minimum-energy smooth harmonic field responsible for opposite-edge
/// discontinuities, preserving interior texture detail, contrast, and alpha verbatim.
/// </summary>
internal static class SeamlessTileFilter
{
    private const int DefaultIterations = 64;
    private const int LargeTextureMaxPixels = 256 * 256;

    internal static RawBitmap MakeSeamless(RawBitmap source)
    {
        int w = source.Width;
        int h = source.Height;
        int count = w * h;
        if (w < 2 || h < 2 || source.Pixels.Length != count)
        {
            return source;
        }

        int[] src = source.Pixels;
        int[] dst = new int[count];

        double[] rIn = new double[count];
        double[] gIn = new double[count];
        double[] bIn = new double[count];

        for (int i = 0; i < count; i++)
        {
            int px = src[i];
            bIn[i] = px & 0xFF;
            gIn[i] = (px >> 8) & 0xFF;
            rIn[i] = (px >> 16) & 0xFF;
        }

        int iterations = count > LargeTextureMaxPixels ? 32 : DefaultIterations;
        double omega = 2.0 / (1.0 + System.Math.Sin(System.Math.PI / System.Math.Max(w, h)));
        if (omega > 1.92) omega = 1.92;

        double[] rSmooth = SolveSmoothComponent(rIn, w, h, iterations, omega);
        double[] gSmooth = SolveSmoothComponent(gIn, w, h, iterations, omega);
        double[] bSmooth = SolveSmoothComponent(bIn, w, h, iterations, omega);

        for (int i = 0; i < count; i++)
        {
            int alpha = src[i] & unchecked((int)0xFF000000);
            int r = ClampByte(rIn[i] - rSmooth[i]);
            int g = ClampByte(gIn[i] - gSmooth[i]);
            int b = ClampByte(bIn[i] - bSmooth[i]);
            dst[i] = alpha | (r << 16) | (g << 8) | b;
        }

        return new RawBitmap(w, h, dst);
    }

    private static double[] SolveSmoothComponent(double[] channel, int w, int h, int iterations, double omega)
    {
        int count = w * h;
        double[] rhs = new double[count];

        // Boundary jump divergence across opposite edges
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            double dx = channel[row + w - 1] - channel[row];
            rhs[row] += dx;
            rhs[row + w - 1] -= dx;
        }

        int lastRow = (h - 1) * w;
        for (int x = 0; x < w; x++)
        {
            double dy = channel[lastRow + x] - channel[x];
            rhs[x] += dy;
            rhs[lastRow + x] -= dy;
        }

        // Solve periodic Poisson equation: S_left + S_right + S_up + S_down - 4*S = rhs
        // using Successive Over-Relaxation (SOR).
        double[] s = new double[count];
        for (int iter = 0; iter < iterations; iter++)
        {
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                int upRow = (y == 0 ? h - 1 : y - 1) * w;
                int dnRow = (y == h - 1 ? 0 : y + 1) * w;

                for (int x = 0; x < w; x++)
                {
                    int left = x == 0 ? w - 1 : x - 1;
                    int right = x == w - 1 ? 0 : x + 1;
                    int idx = row + x;

                    double target = 0.25 * (s[row + left] + s[row + right] + s[upRow + x] + s[dnRow + x] - rhs[idx]);
                    s[idx] += omega * (target - s[idx]);
                }
            }
        }

        // Subtract mean so overall brightness and color balance stay unchanged
        double sum = 0.0;
        for (int i = 0; i < count; i++)
        {
            sum += s[i];
        }
        double mean = sum / count;
        for (int i = 0; i < count; i++)
        {
            s[i] -= mean;
        }

        return s;
    }

    private static int ClampByte(double value)
    {
        int rounded = (int)System.Math.Round(value);
        if (rounded < 0) return 0;
        if (rounded > 255) return 255;
        return rounded;
    }
}
