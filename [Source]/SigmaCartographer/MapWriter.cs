using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    /// <summary> The samples of one row of a tile. </summary>
    internal sealed class MapRow
    {
        internal int y;
        internal bool pole;
        internal int outside;                   // samples beyond the height range of the body
        internal double lat;
        internal double cosLat;
        internal double sinLat;
        internal readonly double[] height;      // from 0 to 1, with an extra sample on both sides
        internal readonly Color[] color;
        internal readonly sbyte[] level;        // below (-1), at (0) or above (1) sea level
        internal readonly Color[] biome;

        internal MapRow(int tile, bool needsHeight, bool needsColor, bool needsLevel, bool needsBiome)
        {
            if (needsHeight) height = new double[tile + 2];
            if (needsColor) color = new Color[tile];
            if (needsLevel) level = new sbyte[tile];
            if (needsBiome) biome = new Color[tile];
        }
    }

    /// <summary>
    /// Turns rows of samples into maps on a worker thread, and writes them to disk as they come in.
    /// Only three rows are needed at any time, so the size of a map isn't limited by memory.
    /// </summary>
    internal sealed class MapWriter : IDisposable
    {
        sealed class Map
        {
            internal string folder;
            internal int number;
            internal PngFormat format;
            internal bool keepOrder;
            internal bool center;
            internal byte[] pixels;
            internal byte[] flipped;
            internal PngQueue png;
            internal Color32[] texture;
        }

        const int queueSize = 64;

        readonly MapSettings s;
        readonly int tile;
        readonly int tileHeight;
        readonly double radiusDelta;
        readonly double dS;
        readonly bool slopes;
        readonly bool forRender;
        readonly double seaLevel;        // as a part of the height range
        readonly bool replace;
        readonly Color[] gradientColor;
        readonly double[] gradientKey;

        readonly bool grayscale;
        readonly Map vertexHeight16, vertexHeight24, height, normal, relief, slope, color, ocean, biome, satHeight, satSlope, satMap, satBiome;
        readonly List<Map> maps = new List<Map>();

        readonly BlockingCollection<object> queue = new BlockingCollection<object>(queueSize);
        readonly ConcurrentBag<MapRow> pool = new ConcurrentBag<MapRow>();
        readonly Thread thread;
        readonly MapRow[] window = new MapRow[3];
        volatile bool cancelled = false;
        volatile Exception error = null;

        sealed class Tile
        {
            internal string path;
            internal string file;
        }

        /// <summary> Slopes need one more sample on every side of a tile. </summary>
        internal bool NeedsBorder { get { return slopes; } }
        /// <summary> How many samples didn't fit into the height range. Only complete once the writer is finished. </summary>
        internal long Outside { get; private set; }
        internal Exception Error { get { return error; } }
        internal bool Finished { get { return !thread.IsAlive; } }

        /// <param name="keepTextures"> Also keeps the pixels of the last tile in memory. </param>
        /// <param name="replace"> Replaces files, for a second attempt at the same export. </param>
        internal MapWriter(MapSettings settings, double radius, double radiusMin, double radiusDelta, bool keepTextures, bool replace)
        {
            this.replace = replace;
            s = settings;
            tile = s.Tile;
            tileHeight = s.TileHeight;
            this.radiusDelta = radiusDelta;
            dS = radius * 2 * Math.PI / s.Width;
            forRender = keepTextures;
            seaLevel = s.body.ocean && radiusDelta > 0 ? (radius - radiusMin) / radiusDelta : double.NegativeInfinity;
            slopes = s.normalMap || s.slopeMap || s.AnySatellite;

            gradientKey = new double[s.altitudeColor.Count];
            gradientColor = new Color[s.altitudeColor.Count];
            for (int i = 0; i < gradientKey.Length; i++)
            {
                gradientKey[i] = s.altitudeColor[i].Key;
                gradientColor[i] = s.altitudeColor[i].Value;
            }

            // From black to white, 16 bits only need one channel. Image editors know that as 16 bit grayscale.
            bool deep = s.bitDepth == 16;
            grayscale = deep && !s.satelliteHeight && s.altitudeColor.SequenceEqual(MapSettings.DefaultAltitudeColor());

            height = Create(s.heightMap, s.satelliteHeight, "HeightMap/", grayscale ? 1 : 4, deep, keepTextures);
            normal = Create(s.normalMap, false, "NormalMap/", forRender ? 4 : 3, deep, keepTextures);
            relief = Create(false, s.AnySatellite, "", 4, deep, false);      // shades the satellite maps
            slope = Create(s.slopeMap, s.satelliteSlope, "SlopeMap/", 3, deep, keepTextures);
            color = Create(s.colorMap, s.satelliteMap, "ColorMap/", 4, deep, keepTextures);
            ocean = Create(s.oceanMap, false, "OceanMap/", 4, deep, keepTextures);
            biome = Create(s.biomeMap, s.satelliteBiome, "BiomeMap/", 3, false, keepTextures);     // has to match the colors of the biomes
            satHeight = Create(s.satelliteHeight, false, "SatelliteHeight/", 3, deep, keepTextures);
            satSlope = Create(s.satelliteSlope, false, "SatelliteSlope/", 3, deep, keepTextures);
            satMap = Create(s.satelliteMap, false, "SatelliteMap/", 3, deep, keepTextures);
            satBiome = Create(s.satelliteBiome, false, "SatelliteBiome/", 3, deep, keepTextures);

            // Not 16 or 24 bits per channel, because the plugin puts the bits together from channels of 8 bits
            vertexHeight16 = Create(s.vertexHeightMap16, false, "VertexHeightMap16/", 3, false, false);
            vertexHeight24 = Create(s.vertexHeightMap24, false, "VertexHeightMap24/", 3, false, false);
            if (vertexHeight16 != null) vertexHeight16.keepOrder = true;
            if (vertexHeight24 != null) vertexHeight24.keepOrder = true;

            if (s.CentersRelief)
            {
                foreach (Map map in new[] { satHeight, satSlope, satMap, satBiome })
                    if (map != null) map.center = true;
            }

            thread = new Thread(Work) { IsBackground = true, Name = "SigmaCartographer", Priority = System.Threading.ThreadPriority.BelowNormal };
            thread.Start();
        }

        Map Create(bool export, bool needed, string folder, int channels, bool deep, bool keepTexture)
        {
            if (!export && !needed) return null;

            PngFormat format = new PngFormat(channels, deep);
            Map map = new Map { folder = folder, format = format, pixels = new byte[tile * format.PixelSize] };

            if (export)
            {
                if (s.flipH) map.flipped = new byte[tile * format.PixelSize];
                if (keepTexture) map.texture = new Color32[tile * tileHeight];
                map.png = new PngQueue(tile, tileHeight, format, replace);
                maps.Add(map);
            }

            return map;
        }

        /// <summary> Where a file goes, if its map has that number. Leaflet needs the names of the tiles, so there the folder gets the number. </summary>
        internal string GetPath(string path, string folder, string file, int number)
        {
            if (number == 0) return path + folder + file;
            if (s.leaflet) return path + folder.TrimEnd('/') + Utility.Number(number) + "/" + file;

            int extension = file.LastIndexOf('.');
            return path + folder + file.Substring(0, extension) + Utility.Number(number) + file.Substring(extension);
        }

        #region Main thread

        /// <summary> The folders of all maps that will be exported. </summary>
        internal List<string> Folders
        {
            get
            {
                List<string> folders = new List<string>();
                foreach (Map map in maps) folders.Add(map.folder);
                return folders;
            }
        }

        /// <summary> Only before the first tile is started. </summary>
        internal void SetNumber(string folder, int number)
        {
            foreach (Map map in maps)
                if (map.folder == folder) map.number = number;
        }

        internal MapRow GetRow()
        {
            if (pool.TryTake(out MapRow row)) return row;
            return new MapRow(tile, slopes || height != null || s.AnyVertexHeightMap, color != null, color != null || ocean != null, biome != null);
        }

        /// <summary> Returns false if the writer is too busy to take it right now. </summary>
        internal bool TryAdd(MapRow row)
        {
            return queue.TryAdd(row, 5);
        }

        internal bool TryStartTile(string path, string file)
        {
            return queue.TryAdd(new Tile { path = path, file = file }, 5);
        }

        internal void Complete()
        {
            queue.CompleteAdding();
        }

        /// <summary> Stops the writer. Whatever isn't finished is deleted. </summary>
        public void Dispose()
        {
            cancelled = true;
            if (!queue.IsAddingCompleted) queue.CompleteAdding();
            thread.Join(5000);
        }

        internal Texture2D GetTexture(string folder)
        {
            foreach (Map map in maps)
            {
                if (map.folder != folder || map.texture == null) continue;

                Texture2D texture = new Texture2D(tile, tileHeight, map.format.channels == 4 ? TextureFormat.RGBA32 : TextureFormat.RGB24, true);
                texture.SetPixels32(map.texture);
                texture.Apply();
                return texture;
            }

            return null;
        }

        #endregion

        #region Worker thread

        void Work()
        {
            try
            {
                foreach (object item in queue.GetConsumingEnumerable())
                {
                    if (cancelled) break;

                    if (item is Tile start)
                        StartTile(start);
                    else
                        AddRow((MapRow)item);
                }

                if (!cancelled)
                {
                    foreach (Map map in maps) map.png.Finish();
                }
            }
            catch (Exception e)
            {
                error = e;
            }
            finally
            {
                foreach (Map map in maps) map.png.Dispose();
            }

            // Keep the main thread from waiting on a full queue
            if (error != null)
            {
                foreach (object item in queue.GetConsumingEnumerable()) { }
            }
        }

        int written;

        void StartTile(Tile start)
        {
            written = 0;

            foreach (Map map in maps)
                map.png.Start(GetPath(start.path, map.folder, start.file, map.number));
        }

        void AddRow(MapRow row)
        {
            if (!slopes)
            {
                WriteRow(row, null, null);
                pool.Add(row);
            }
            else
            {
                window[0] = window[1];
                window[1] = window[2];
                window[2] = row;

                if (window[0] == null) return;

                // Rows arrive from the top, unless the map is flipped
                MapRow south = window[0].y < window[2].y ? window[0] : window[2];
                MapRow north = window[0].y < window[2].y ? window[2] : window[0];
                WriteRow(window[1], south, north);
                pool.Add(window[0]);
                window[0] = null;
            }

            if (written < tileHeight) return;

            for (int i = 0; i < window.Length; i++)
            {
                if (window[i] != null) pool.Add(window[i]);
                window[i] = null;
            }
        }

        void WriteRow(MapRow row, MapRow south, MapRow north)
        {
            Outside += row.outside;

            if (vertexHeight16 != null) DrawVertexHeight(row, vertexHeight16, 0xFFFF);
            if (vertexHeight24 != null) DrawVertexHeight(row, vertexHeight24, 0xFFFFFF);
            if (height != null) DrawHeight(row);
            if (slopes) DrawSlopes(row, south, north);
            if (color != null) DrawColor(row);
            if (ocean != null) DrawOcean(row);
            if (biome != null) DrawBiome(row);
            if (satHeight != null) DrawSatellite(height, satHeight);
            if (satSlope != null) DrawSatellite(slope, satSlope);
            if (satMap != null) DrawSatellite(color, satMap);
            if (satBiome != null) DrawSatellite(biome, satBiome);

            foreach (Map map in maps)
            {
                byte[] pixels = map.pixels;

                if (map.center)
                {
                    // The row starts at 90 degrees west, but the image has to start at 180
                    int from = (tile / 4 - 1) * map.format.PixelSize;
                    Buffer.BlockCopy(pixels, from, map.flipped, 0, pixels.Length - from);
                    Buffer.BlockCopy(pixels, 0, map.flipped, pixels.Length - from, from);
                    pixels = map.flipped;
                }
                else if (s.flipH && !map.keepOrder)
                {
                    int n = map.format.PixelSize;
                    for (int x = 0, from = (tile - 1) * n, to = 0; x < tile; x++, from -= n)
                        for (int k = 0; k < n; k++)
                            map.flipped[to++] = pixels[from + k];
                    pixels = map.flipped;
                }

                map.png.WriteRow(pixels);

                if (map.texture != null)
                {
                    // Only for renders, which always have 8 bits
                    int n = map.format.channels;
                    int target = (tileHeight - 1 - written) * tile;     // textures start from the bottom
                    for (int x = 0, i = 0; x < tile; x++, i += n)
                        map.texture[target + x] = new Color32(pixels[i], pixels[i + 1], pixels[i + 2], n == 4 ? pixels[i + 3] : (byte)255);
                }
            }

            written++;
        }

        static byte ToByte(float value)
        {
            if (!(value > 0)) return 0;
            if (value >= 1) return 255;

            // Mono calculates with more precision than Unity unless it's told not to, and would round some pixels the other way
            float scaled = (float)(value * 255f);
            return (byte)(float)(scaled + 0.5f);
        }

        static void Set(Map map, int x, Color color)
        {
            byte[] pixels = map.pixels;
            int i = x * map.format.PixelSize;

            if (map.format.deep)
            {
                SetDeep(pixels, i, color.r);
                SetDeep(pixels, i + 2, color.g);
                SetDeep(pixels, i + 4, color.b);
                if (map.format.channels == 4) SetDeep(pixels, i + 6, color.a);
                return;
            }

            pixels[i] = ToByte(color.r);
            pixels[i + 1] = ToByte(color.g);
            pixels[i + 2] = ToByte(color.b);
            if (map.format.channels == 4) pixels[i + 3] = ToByte(color.a);
        }

        /// <summary> PNGs start with the high byte. </summary>
        static void SetDeep(byte[] pixels, int i, double value)
        {
            int number = !(value > 0) ? 0 : value >= 1 ? 65535 : (int)(value * 65535 + 0.5);
            pixels[i] = (byte)(number >> 8);
            pixels[i + 1] = (byte)number;
        }

        static float Get(Map map, int x, int channel)
        {
            int i = x * map.format.PixelSize;
            if (map.format.deep) return ((map.pixels[i + channel * 2] << 8) | map.pixels[i + channel * 2 + 1]) / 65535f;
            return map.pixels[i + channel] / 255f;
        }

        /// <summary>
        /// The format of KopernicusExpansion: blue is the low byte, green the next one, and red the high byte. With 16 bits, red stays empty.
        /// The terrain system counts the longitude in the other direction and starts at 90 degrees, so the columns have to be moved.
        /// Every pixel ends up exactly where the plugin looks for it.
        /// </summary>
        void DrawVertexHeight(MapRow row, Map map, int max)
        {
            byte[] pixels = map.pixels;

            // The column at 90 degrees east comes first, and from there it goes west
            int first = tile / 4 * 3 - s.FlipShift + (s.LONoffset == 0 ? 0 : tile / 4);

            for (int i = 0, n = 0; i < tile; i++, n += 3)
            {
                int x = (first - i + tile) % tile;
                int number = (int)(row.height[x + 1] * max + 0.5);
                pixels[n] = (byte)(number >> 16);
                pixels[n + 1] = (byte)(number >> 8);
                pixels[n + 2] = (byte)number;
            }
        }

        void DrawHeight(MapRow row)
        {
            int last = gradientKey.Length - 1;

            for (int x = 0; x < tile; x++)
            {
                double altitude = row.height[x + 1];

                if (grayscale)
                {
                    SetDeep(height.pixels, x * 2, altitude);
                    continue;
                }

                Color result = Color.black;

                for (int k = 0; k <= last; k++)
                {
                    if (k == last)
                    {
                        result = gradientColor[k];
                    }
                    else if (gradientKey[k + 1] > altitude)
                    {
                        result = Color.Lerp(gradientColor[k], gradientColor[k + 1], (float)((altitude - gradientKey[k]) / (gradientKey[k + 1] - gradientKey[k])));
                        break;
                    }
                }

                Set(height, x, result);
            }
        }

        void DrawSlopes(MapRow row, MapRow south, MapRow north)
        {
            double[] heights = row.height;

            for (int x = 0; x < tile; x++)
            {
                // Force slope = 0 at the poles
                if (row.pole)
                {
                    if (normal != null) Set(normal, x, forRender ? new Color(0.5f, 0.5f, 0.5f, 0.5f) : flatNormal);
                    if (relief != null) Set(relief, x, new Color(0.5f, 0.5f, 0.5f, 0.5f));
                    if (slope != null) Set(slope, x, s.slopeMin);
                    continue;
                }

                double dX = heights[x + 2] * radiusDelta - heights[x] * radiusDelta;
                double dY = north.height[x + 1] * radiusDelta - south.height[x + 1] * radiusDelta;

                if (relief != null) DrawRelief(relief, x, dX, dY);

                if (normal != null)
                {
                    if (forRender)
                        DrawRelief(normal, x, dX, dY);
                    else
                        DrawNormal(x, heights, south.height[x + 1], north.height[x + 1]);
                }

                if (slope != null)
                {
                    Vector3d n = Vector3d.Cross(new Vector3d(dS, 0, dX), new Vector3d(0, dS, dY));
                    double angle = Vector3d.Angle(new Vector3d(0, 0, 1), n) / 90d;
                    if (angle > 1) angle = 2 - angle;
                    Set(slope, x, Color.Lerp(s.slopeMin, s.slopeMax, (float)angle));
                }
            }
        }

        void DrawRelief(Map map, int x, double dX, double dY)
        {
            float slopeX = Slope(dX);
            float slopeY = Slope(-dY);
            Set(map, x, new Color(slopeY, slopeY, slopeY, slopeX));
        }

        static readonly Color flatNormal = new Color(0.5f, 0.5f, 1);

        /// <summary>
        /// Ready to be saved as DXT5nm, which moves red to alpha: red is brighter where the ground faces the right side of the image, green where it faces north.
        /// The right side is the west on flipped maps, such as the textures of the game. Blue is white, and the sea is flat.
        /// Without an alpha channel, because image editors would use it as transparency.
        /// </summary>
        void DrawNormal(int x, double[] heights, double south, double north)
        {
            if (heights[x + 1] <= seaLevel)
            {
                Set(normal, x, flatNormal);
                return;
            }

            // The shore ends at the surface of the water, not at the sea floor
            double dX = Math.Max(heights[x + 2], seaLevel) * radiusDelta - Math.Max(heights[x], seaLevel) * radiusDelta;
            double dY = Math.Max(north, seaLevel) * radiusDelta - Math.Max(south, seaLevel) * radiusDelta;
            Set(normal, x, new Color(Slope(s.flipH ? dX : -dX), Slope(-dY), 1));
        }

        float Slope(double d)
        {
            return (float)((1 + d / Math.Sqrt(d * d + dS * dS) * s.normalStrength) / 2);
        }

        void DrawColor(MapRow row)
        {
            Color oceanColor = s.oceanColor.Value;

            for (int x = 0; x < tile; x++)
            {
                Color result = row.color[x];
                result.a = 1;

                if (!s.oceanFloor)
                {
                    if (row.level[x] <= 0)
                        result = oceanColor;
                    else if (s.alpha)
                        result.a = 0;
                }

                Set(color, x, result);
            }
        }

        void DrawOcean(MapRow row)
        {
            Color oceanColor = s.oceanColor.Value;

            for (int x = 0; x < tile; x++)
                Set(ocean, x, row.level[x] < 0 ? oceanColor : new Color(0, 0, 0, 0));
        }

        void DrawBiome(MapRow row)
        {
            for (int x = 0; x < tile; x++)
                Set(biome, x, row.biome[x]);
        }

        void DrawSatellite(Map source, Map target)
        {
            for (int x = 0; x < tile; x++)
            {
                Color result = new Color(Get(source, x, 0), Get(source, x, 1), Get(source, x, 2), 1);
                float shadow = Get(relief, x, 3);
                shadow = (float)(shadow - 0.5f);
                Set(target, x, Color.Lerp(result, shadow > 0 ? Color.black : Color.white, Math.Abs(shadow)));
            }
        }

        #endregion
    }
}
