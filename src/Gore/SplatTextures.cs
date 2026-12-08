using System.Collections.Generic;
using Godot;

namespace Badmageddon.Gore;

/// <summary>
/// Generates blood splat textures at startup (metaballs: one fat blob, a few lumps,
/// a ring of droplets). No art files needed; swap for hand-painted ones whenever.
/// </summary>
public static class SplatTextures
{
    public static Texture2D[] Generate(int count, int size, ulong seed)
    {
        var rng = new RandomNumberGenerator { Seed = seed };
        var result = new Texture2D[count];
        for (int i = 0; i < count; i++)
            result[i] = ImageTexture.CreateFromImage(MakeOne(rng, size));
        return result;
    }

    static Image MakeOne(RandomNumberGenerator rng, int size)
    {
        var blobs = new List<(Vector2 c, float r)>();
        var center = new Vector2(size, size) * 0.5f;

        blobs.Add((center, size * 0.17f));
        int lumps = rng.RandiRange(4, 7);
        for (int i = 0; i < lumps; i++)
            blobs.Add((center + RandomOffset(rng, size * 0.15f), size * rng.RandfRange(0.05f, 0.11f)));
        int drops = rng.RandiRange(8, 14);
        for (int i = 0; i < drops; i++)
        {
            float angle = rng.Randf() * Mathf.Tau;
            float dist = size * rng.RandfRange(0.25f, 0.44f);
            blobs.Add((center + Vector2.FromAngle(angle) * dist, size * rng.RandfRange(0.01f, 0.03f)));
        }

        var bright = new Color(0.62f, 0.02f, 0.04f);
        var dark = new Color(0.28f, 0.0f, 0.02f);
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);

        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            float field = 0f;
            foreach (var (c, r) in blobs)
                field += r * r / Mathf.Max(p.DistanceSquaredTo(c), 1e-4f);

            float alpha = Mathf.Clamp((field - 0.8f) / 0.4f, 0f, 1f);
            var col = bright.Lerp(dark, Mathf.Clamp(field / 4f, 0f, 1f));
            img.SetPixel(x, y, new Color(col.R, col.G, col.B, alpha));
        }

        img.GenerateMipmaps();
        return img;
    }

    static Vector2 RandomOffset(RandomNumberGenerator rng, float radius)
        => Vector2.FromAngle(rng.Randf() * Mathf.Tau) * rng.Randf() * radius;
}
