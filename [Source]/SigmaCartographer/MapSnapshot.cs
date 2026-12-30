using System.Collections;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    /// <summary>
    /// A copy of the pixels of a map. Kopernicus can unload the original at any time,
    /// which would crash the game if another thread was reading it.
    /// </summary>
    internal class MapSnapshot : MapSO
    {
        Color32[] bytes;

        // Only for maps that are more precise than that
        Color[] floats;

        internal static MapSnapshot Create(MapSO map)
        {
            MapSnapshot copy = CreateInstance<MapSnapshot>();
            copy._name = map.MapName;
            copy._width = map.Width;
            copy._height = map.Height;
            copy._bpp = map.BitsPerPixel;
            copy._rowWidth = copy._width * copy._bpp;
            copy.bytes = new Color32[copy._width * copy._height];
            return copy;
        }

        /// <summary> Reads the original on the main thread, a bit in every frame. </summary>
        internal IEnumerable Fill(MapSO map, JobRunner runner)
        {
            for (int y = 0, i = 0; y < _height; y++)
            {
                for (int x = 0; x < _width; x++, i++)
                {
                    Color exact = map.GetPixelColor(x, y);
                    Color32 rounded = map.GetPixelColor32(x, y);
                    bytes[i] = rounded;

                    if (floats == null && !Same(exact, rounded))
                    {
                        floats = new Color[bytes.Length];
                        for (int k = 0; k < i; k++) floats[k] = bytes[k];
                    }

                    if (floats != null) floats[i] = exact;
                }

                if (runner.OutOfTime) yield return null;
            }

            _isCompiled = true;
        }

        // The operator of Unity ignores small differences
        static bool Same(Color a, Color b)
        {
            return a.r.Equals(b.r) && a.g.Equals(b.g) && a.b.Equals(b.b) && a.a.Equals(b.a);
        }

        Color Pixel(int x, int y)
        {
            int i = y * _width + x;
            return floats != null ? floats[i] : (Color)bytes[i];
        }

        public override Color GetPixelColor(int x, int y)
        {
            return Pixel(x, y);
        }

        public override Color32 GetPixelColor32(int x, int y)
        {
            return bytes[y * _width + x];
        }

        public override float GetPixelFloat(int x, int y)
        {
            Color pixel = Pixel(x, y);

            switch ((MapDepth)_bpp)
            {
                case MapDepth.Greyscale: return pixel.r;
                case MapDepth.HeightAlpha: return 0.5f * (pixel.r + pixel.a);
                case MapDepth.RGB: return (1f / 3f) * (pixel.r + pixel.g + pixel.b);
                default: return 0.25f * (pixel.r + pixel.g + pixel.b + pixel.a);
            }
        }

        public override HeightAlpha GetPixelHeightAlpha(int x, int y)
        {
            Color pixel = Pixel(x, y);
            return new HeightAlpha(pixel.r, (MapDepth)_bpp == MapDepth.HeightAlpha || (MapDepth)_bpp == MapDepth.RGBA ? pixel.a : 1);
        }

        public override byte GetPixelByte(int x, int y)
        {
            return bytes[y * _width + x].r;
        }

        public override byte GreyByte(int x, int y)
        {
            return GetPixelByte(x, y);
        }

        public override float GreyFloat(int x, int y)
        {
            return Pixel(x, y).r;
        }

        public override byte[] PixelByte(int x, int y)
        {
            Color32 c = bytes[y * _width + x];

            switch ((MapDepth)_bpp)
            {
                case MapDepth.Greyscale: return new[] { c.r };
                case MapDepth.HeightAlpha: return new[] { c.r, c.a };
                case MapDepth.RGB: return new[] { c.r, c.g, c.b };
                default: return new[] { c.r, c.g, c.b, c.a };
            }
        }
    }
}
