using Imagenid.Core.Model;
using SkiaSharp;

namespace Imagenid.Core.Rendering;

public static class ColorFilterBuilder
{
    public static bool HasAdjustments(
        float brightness, float contrast, float saturation,
        float hue, float temperature, float exposure, ImageFilterPreset preset) =>
        MathF.Abs(brightness) > 0.01f ||
        MathF.Abs(contrast) > 0.01f ||
        MathF.Abs(saturation) > 0.01f ||
        MathF.Abs(hue) > 0.01f ||
        MathF.Abs(temperature) > 0.01f ||
        MathF.Abs(exposure) > 0.01f ||
        preset != ImageFilterPreset.None;

    public static SKColorFilter? Create(
        float brightness, float contrast, float saturation,
        float hue, float temperature, float exposure, ImageFilterPreset preset)
    {
        if (!HasAdjustments(brightness, contrast, saturation, hue, temperature, exposure, preset))
            return null;

        float[] m = Identity();

        // Preset base adjustments
        switch (preset)
        {
            case ImageFilterPreset.Vivid:
                contrast += 18; saturation += 35; brightness += 4;
                break;
            case ImageFilterPreset.Noir:
                saturation = -100; contrast += 38; brightness -= 6;
                break;
            case ImageFilterPreset.Vintage:
                contrast -= 8; saturation -= 22; temperature += 22;
                break;
            case ImageFilterPreset.Warm:
                temperature += 32; saturation += 12;
                break;
            case ImageFilterPreset.Cool:
                temperature -= 32; saturation += 8;
                break;
            case ImageFilterPreset.Dramatic:
                contrast += 42; saturation -= 15; exposure -= 10;
                break;
            case ImageFilterPreset.Fade:
                contrast -= 22; brightness += 10; saturation -= 18;
                break;
            case ImageFilterPreset.Sepia:
                m = Concat(m, SepiaMatrix());
                break;
            case ImageFilterPreset.Invert:
                m = Concat(m, InvertMatrix());
                break;
        }

        // Exposure (multiplicative gain)
        if (MathF.Abs(exposure) > 0.01f)
        {
            float e = MathF.Pow(2f, Math.Clamp(exposure, -100f, 100f) / 65f);
            m = Concat(m, ScaleMatrix(e, e, e));
        }

        // Brightness (-100..100 -> -0.5..0.5 bias)
        if (MathF.Abs(brightness) > 0.01f)
        {
            float b = Math.Clamp(brightness, -100f, 100f) / 100f * 0.55f;
            m = Concat(m, TranslateMatrix(b, b, b));
        }

        // Contrast (-100..100)
        if (MathF.Abs(contrast) > 0.01f)
        {
            float c = Math.Clamp(1f + contrast / 100f * 0.9f, 0.1f, 3f);
            float t = 0.5f * (1f - c);
            m = Concat(m, [
                c, 0, 0, 0, t,
                0, c, 0, 0, t,
                0, 0, c, 0, t,
                0, 0, 0, 1, 0
            ]);
        }

        // Temperature (-100 cool blue .. +100 warm amber)
        if (MathF.Abs(temperature) > 0.01f)
        {
            float temp = Math.Clamp(temperature, -100f, 100f) / 100f * 0.22f;
            m = Concat(m, [
                1 + temp, 0, 0, 0, temp * 0.18f,
                0, 1 + temp * 0.15f, 0, 0, 0,
                0, 0, 1 - temp, 0, -temp * 0.18f,
                0, 0, 0, 1, 0
            ]);
        }

        // Saturation (-100..100)
        if (MathF.Abs(saturation) > 0.01f)
        {
            float s = Math.Clamp(1f + saturation / 100f, 0f, 3f);
            float rw = 0.2126f * (1 - s);
            float gw = 0.7152f * (1 - s);
            float bw = 0.0722f * (1 - s);
            m = Concat(m, [
                rw + s, gw, bw, 0, 0,
                rw, gw + s, bw, 0, 0,
                rw, gw, bw + s, 0, 0,
                0, 0, 0, 1, 0
            ]);
        }

        // Hue rotation (-180..180 deg)
        if (MathF.Abs(hue) > 0.01f)
        {
            float rad = hue * MathF.PI / 180f;
            float cos = MathF.Cos(rad);
            float sin = MathF.Sin(rad);
            const float lumR = 0.213f, lumG = 0.715f, lumB = 0.072f;
            m = Concat(m, [
                lumR + cos * (1 - lumR) + sin * (-lumR), lumG + cos * (-lumG) + sin * (-lumG), lumB + cos * (-lumB) + sin * (1 - lumB), 0, 0,
                lumR + cos * (-lumR) + sin * 0.143f, lumG + cos * (1 - lumG) + sin * 0.140f, lumB + cos * (-lumB) + sin * (-0.283f), 0, 0,
                lumR + cos * (-lumR) + sin * (-(1 - lumR)), lumG + cos * (-lumG) + sin * lumG, lumB + cos * (1 - lumB) + sin * lumB, 0, 0,
                0, 0, 0, 1, 0
            ]);
        }

        return SKColorFilter.CreateColorMatrix(m);
    }

    private static float[] Identity() =>
    [
        1, 0, 0, 0, 0,
        0, 1, 0, 0, 0,
        0, 0, 1, 0, 0,
        0, 0, 0, 1, 0
    ];

    private static float[] ScaleMatrix(float r, float g, float b) =>
    [
        r, 0, 0, 0, 0,
        0, g, 0, 0, 0,
        0, 0, b, 0, 0,
        0, 0, 0, 1, 0
    ];

    private static float[] TranslateMatrix(float r, float g, float b) =>
    [
        1, 0, 0, 0, r,
        0, 1, 0, 0, g,
        0, 0, 1, 0, b,
        0, 0, 0, 1, 0
    ];

    private static float[] SepiaMatrix() =>
    [
        0.393f, 0.769f, 0.189f, 0, 0,
        0.349f, 0.686f, 0.168f, 0, 0,
        0.272f, 0.534f, 0.131f, 0, 0,
        0, 0, 0, 1, 0
    ];

    private static float[] InvertMatrix() =>
    [
        -1, 0, 0, 0, 1,
        0, -1, 0, 0, 1,
        0, 0, -1, 0, 1,
        0, 0, 0, 1, 0
    ];

    private static float[] Concat(float[] a, float[] b)
    {
        var r = new float[20];
        for (int row = 0; row < 4; row++)
        {
            for (int col = 0; col < 5; col++)
            {
                float sum = 0f;
                for (int k = 0; k < 4; k++)
                    sum += b[row * 5 + k] * a[k * 5 + col];
                if (col == 4) sum += b[row * 5 + 4];
                r[row * 5 + col] = sum;
            }
        }
        return r;
    }
}
