using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    /// <summary> Exports the maps of a body. </summary>
    internal class MapGenerator : Job
    {
        // Checking the clock takes time too
        const int samplesPerCheck = 16;

        // Samples per second of earlier exports, to guess how long the next one takes
        static readonly Dictionary<string, double> speed = new Dictionary<string, double>();

        readonly MapSettings original;
        readonly MapSettings s;
        readonly string subfolder;
        readonly bool keepTextures;
        readonly bool ready;

        TerrainSampler sampler;
        MapWriter writer;
        MapThreads threads;
        readonly Dictionary<MapSO, MapSnapshot> snapshots = new Dictionary<MapSO, MapSnapshot>();

        /// <param name="subfolder"> Goes between the export folder and the folders of the maps. </param>
        /// <param name="keepTextures"> Makes the maps available to GetTexture(), until CleanUp() is called. </param>
        internal MapGenerator(MapSettings settings, string subfolder = "", bool keepTextures = false) : this(settings, settings, subfolder, keepTextures)
        {
        }

        /// <param name="original"> What to save, if it isn't the same as what to export. </param>
        internal MapGenerator(MapSettings settings, MapSettings original, string subfolder = "", bool keepTextures = false)
        {
            this.original = original;
            this.subfolder = subfolder;
            this.keepTextures = keepTextures;

            s = settings.Clone();
            s.RemoveUnavailable();
            s.oceanColor = s.OceanColor;
            ready = s.Any;

            title = Utility.DisplayName(s.body) + ": " + (ready ? s.MapNames() : "nothing to export") + " (" + s.Size() + ")";
        }

        internal static Job Create(MapSettings settings)
        {
            List<MapSettings> parts = Split(settings);

            if (parts.Count == 0) return new MapGenerator(settings);
            if (parts.Count == 1) return new MapGenerator(parts[0], settings);
            return new MapGeneratorPair(settings, parts);
        }

        /// <summary> Not all maps can always be made at the same time. Returns nothing if the body doesn't have any of them. </summary>
        static List<MapSettings> Split(MapSettings settings)
        {
            List<MapSettings> parts = new List<MapSettings>();
            MapSettings rest = settings.Clone();
            rest.RemoveUnavailable();

            MapSettings relief = rest.FitsRelief ? null : rest.ForRelief();
            MapSettings vertexHeight = !rest.AnyVertexHeightMap || rest.FitsVertexHeightMap ? null : rest.ForVertexHeightMap();

            if (relief != null) rest.satelliteHeight = rest.satelliteSlope = rest.satelliteMap = rest.satelliteBiome = false;
            if (vertexHeight != null) rest.vertexHeightMap16 = rest.vertexHeightMap24 = false;

            if (rest.Any) parts.Add(rest);
            if (relief != null) parts.Add(relief);
            if (vertexHeight != null) parts.Add(vertexHeight);
            return parts;
        }

        internal override ConfigNode ToNode()
        {
            return original.ToNode();
        }

        internal Texture2D GetTexture(string map)
        {
            return writer?.GetTexture(map);
        }

        /// <summary> Returns null until something similar has been exported. </summary>
        internal static TimeSpan? Guess(MapSettings settings)
        {
            List<MapSettings> parts = Split(settings);
            if (parts.Count == 0) return null;

            double seconds = 0;

            foreach (MapSettings part in parts)
            {
                if (!speed.TryGetValue(SpeedKey(part), out double samples)) return null;
                seconds += (double)part.Width * part.Width / 2 / samples;
            }

            return TimeSpan.FromSeconds(seconds);
        }

        static string SpeedKey(MapSettings s)
        {
            return s.body.name + (s.AnyTerrain ? "/terrain" : "") + (s.colorMap || s.satelliteMap ? "/color" : "") + (s.biomeMap || s.satelliteBiome ? "/biome" : "");
        }

        internal override IEnumerator Run(JobRunner runner)
        {
            if (!ready)
            {
                Debug.LOG("MapGenerator", "WARNING - " + s.body.name + " doesn't have any of the requested maps.");
                progress = 1;
                yield break;
            }

            int width = s.Width;
            int tile = s.Tile;
            int tileHeight = s.TileHeight;

            if (width % tile != 0 || (width / 2) % tileHeight != 0)
                Debug.LOG("MapGenerator", "WARNING - Tiles of " + tile + " don't fit evenly into a map of " + width + " x " + width / 2 + ".");

            TryParse.Path(s.exportFolder, s.body, out string path);
            path += subfolder;
            folder = path;

            // Leaflet needs its zoom levels side by side
            string levelFolder = s.level != null ? s.level + "/" : "";

            bool anyTerrain = s.AnyTerrain;
            PQS pqs = s.body.pqsController;
            if (anyTerrain) sampler = new TerrainSampler(pqs);
            writer = new MapWriter(s, sampler?.radius ?? s.body.Radius, sampler?.radiusMin ?? s.body.Radius, sampler?.radiusDelta ?? 0, keepTextures, false);

            // List the tiles from the north west to the south east
            List<int[]> tiles = new List<int[]>();
            int current = 0;

            for (int j = Math.Max(0, width / 2 - tile); j >= 0; j -= tile)
            {
                for (int i = 0; i < width; i += tile)
                {
                    // Tiles go by the number that ends up in their name
                    if (s.Print(Flip(current))) tiles.Add(new[] { i, j, current });
                    current++;
                }
            }

            List<Tile> work = new List<Tile>();
            foreach (int[] t in tiles)
            {
                int position = Flip(t[2]);
                string file = s.leaflet ? levelFolder + position % s.Columns + "/" + position / s.Columns + ".png" : "Tile" + position.ToString("D4") + ".png";
                work.Add(new Tile { i = t[0], j = t[1], path = path, file = file });
            }

            // Never replace the files of an earlier export. All tiles of a map get the same number, so that they stay together.
            Dictionary<string, int> numbers = new Dictionary<string, int>();

            foreach (string map in writer.Folders)
            {
                int number = 0;

                for (int n = 0; n < work.Count; n++)
                {
                    if (runner.OutOfTime) yield return null;

                    if (!File.Exists(writer.GetPath(path, map, work[n].file, number))) continue;

                    number++;
                    n = -1;
                }

                numbers[map] = number;
                writer.SetNumber(map, number);
            }

            WriteInfo(path, numbers);

            bool done = false;

            if (UserSettings.UseCores && work.Count > 0)
            {
                int cores = Cores();
                string reason = "only one is available";
                SamplerSet[] sets = null;
                long samples = (long)work.Count * tile * tileHeight;

                while (cores > 1)
                {
                    SamplerSet original = new SamplerSet { terrain = sampler, biomes = NeedsBiomes ? s.body.BiomeMap : null };
                    sets = TerrainCloner.Create(cores, pqs, original, snapshots, out MapSO missing, out reason);
                    if (missing == null) break;

                    // Reading a pixel of a map takes about an eighth of the time of a sample, so for small exports it isn't worth it
                    if (snapshots.Count == 0 && TerrainCloner.CountPixels(pqs) > samples * 5)
                    {
                        reason = "copying its maps would take longer than the export";
                        break;
                    }

                    MapSnapshot snapshot = MapSnapshot.Create(missing);
                    snapshots[missing] = snapshot;
                    foreach (object step in snapshot.Fill(missing, runner)) yield return step;
                }

                if (sets == null)
                {
                    Debug.LOG("MapGenerator", s.body.name + " uses one thread: " + reason + ".");
                }
                else
                {
                    Debug.LOG("MapGenerator", s.body.name + " uses " + cores + " threads.");
                    threads = new MapThreads(this, sets, work);

                    while (!threads.Finished)
                    {
                        progress = threads.Progress;
                        yield return null;
                    }

                    done = threads.Error == null;

                    if (!done)
                    {
                        Check();
                        Debug.LOG("MapGenerator", "WARNING - Starting again with one thread. " + threads.Error);
                        writer.Dispose();
                        writer = new MapWriter(s, sampler?.radius ?? s.body.Radius, sampler?.radiusMin ?? s.body.Radius, sampler?.radiusDelta ?? 0, keepTextures, true);
                        foreach (KeyValuePair<string, int> pair in numbers) writer.SetNumber(pair.Key, pair.Value);
                    }

                    threads = null;
                }
            }

            for (int n = 0; n < work.Count && !done; n++)
            {
                while (!writer.TryStartTile(work[n].path, work[n].file)) { Check(); if (runner.OutOfTime) yield return null; }

                foreach (object step in SampleTile(runner, new TileSampler(this, work[n]), (double)n / work.Count, 1.0 / work.Count))
                {
                    Check();
                    yield return step;
                }
            }

            writer.Complete();
            while (!writer.Finished) yield return null;
            Check();

            if (writer.Outside > 0 && (s.heightMap || s.AnyVertexHeightMap))
                warning = "The body is higher or lower than it claims to be, which was cut off at " + writer.Outside + " points.";

            speed[SpeedKey(s)] = (double)tiles.Count * tile * tileHeight / Math.Max(0.001, runner.Elapsed.TotalSeconds);
            progress = 1;
        }

        bool NeedsBiomes
        {
            get { return s.biomeMap || s.satelliteBiome; }
        }

        static int Cores()
        {
            int all = Environment.ProcessorCount;
            int time = UserSettings.FrameTime;
            return Math.Max(1, time < 30 ? all / 4 : time < 150 ? all / 2 : all - 2);
        }

        void Check()
        {
            if (writer.Error != null) throw new Exception("Couldn't write the maps: " + writer.Error.Message, writer.Error);
        }

        /// <summary> Samples a tile on the main thread, a bit in every frame. </summary>
        IEnumerable SampleTile(JobRunner runner, TileSampler samples, double startProgress, double tileProgress)
        {
            sampler?.Open();

            for (int n = 0; n < samples.rows; n++)
            {
                MapRow row = writer.GetRow();
                samples.StartRow(row, n);

                for (int x = samples.firstX; x < samples.lastX; x += samplesPerCheck)
                {
                    if (runner.OutOfTime)
                    {
                        progress = startProgress + tileProgress * (n + (double)x / s.Tile) / samples.rows;
                        sampler?.Close();
                        yield return null;
                        sampler?.Open();
                    }

                    samples.Sample(sampler, s.body.BiomeMap, row, x, Math.Min(x + samplesPerCheck, samples.lastX));
                }

                while (!writer.TryAdd(row))
                {
                    if (!runner.OutOfTime && writer.Error == null) continue;

                    sampler?.Close();
                    yield return null;
                    sampler?.Open();
                }
            }

            sampler?.Close();
        }

        sealed class Tile
        {
            internal int i;
            internal int j;
            internal string path;
            internal string file;
        }

        /// <summary> Knows where the pixels of a tile are, and what has to be sampled there. Several threads can use it at once. </summary>
        sealed class TileSampler
        {
            readonly MapGenerator map;
            readonly MapSettings s;
            readonly int j;
            readonly int width;
            readonly int tile;
            readonly int tileHeight;
            readonly int border;
            readonly bool anyTerrain, anyHeight, anyColor, anyLevel, anyBiome;
            readonly double radius, radiusMin, radiusDelta;

            // All pixels of a column share their longitude
            readonly double[] lonRad;
            readonly double[] cosLon;
            readonly double[] sinLon;

            internal readonly int rows;
            internal readonly int firstX;
            internal readonly int lastX;

            internal TileSampler(MapGenerator map, Tile target)
            {
                this.map = map;
                s = map.s;
                j = target.j;
                width = s.Width;
                tile = s.Tile;
                tileHeight = s.TileHeight;
                border = map.writer.NeedsBorder ? 1 : 0;
                rows = tileHeight + 2 * border;
                firstX = -border;
                lastX = tile + border;

                anyTerrain = map.sampler != null;
                anyHeight = s.heightMap || s.AnyVertexHeightMap || map.writer.NeedsBorder;
                anyColor = s.colorMap || s.satelliteMap;
                anyLevel = anyColor || s.oceanMap;
                anyBiome = map.NeedsBiomes;

                if (anyTerrain)
                {
                    radius = map.sampler.radius;
                    radiusMin = map.sampler.radiusMin;
                    radiusDelta = map.sampler.radiusDelta;
                }

                lonRad = new double[tile + 2];
                cosLon = new double[tile + 2];
                sinLon = new double[tile + 2];

                for (int x = -1; x < tile + 1; x++)
                {
                    double lon = ((target.i + x + s.FlipShift) * 360d / width + s.LONoffset) % 360d - 180d;
                    lon = ((lon % 360) + 360) % 360;

                    lonRad[x + 1] = lon * Math.PI / 180d;
                    cosLon[x + 1] = Math.Cos(lon * (Math.PI / 180d));
                    sinLon[x + 1] = Math.Sin(lon * (Math.PI / 180d));
                }
            }

            /// <param name="n"> The rows of a PNG start at the top. </param>
            internal void StartRow(MapRow row, int n)
            {
                int y = s.flipV ? n - border : tileHeight - 1 + border - n;
                double lat = map.Latitude(j + y, width);

                row.y = y;
                row.outside = 0;
                row.lat = lat;
                row.cosLat = Math.Cos(lat * (Math.PI / 180d));
                row.sinLat = Math.Sin(lat * (Math.PI / 180d));
                row.pole = map.Latitude(j + y - 1, width) - lat > 90 || lat - map.Latitude(j + y + 1, width) > 90;
            }

            internal void Sample(TerrainSampler sampler, CBAttributeMapSO biomes, MapRow row, int from, int to)
            {
                bool rowInside = row.y > -1 && row.y < tileHeight;
                double cosLat = row.cosLat;
                double sinLat = row.sinLat;

                for (int x = from; x < to; x++)
                {
                    bool inside = rowInside && x > -1 && x < tile;

                    if (anyTerrain)
                    {
                        double height = sampler.Height(new Vector3d(cosLat * cosLon[x + 1], sinLat, cosLat * sinLon[x + 1]).normalized);

                        if (anyHeight)
                        {
                            double value = (!s.oceanFloor && height < radius ? radius : height) - radiusMin;
                            value = radiusDelta > 0 ? value / radiusDelta : 0;
                            if (inside && (value < -1e-9 || value > 1 + 1e-9)) row.outside++;
                            row.height[x + 1] = value < 0 ? 0 : value > 1 ? 1 : value;
                        }

                        if (anyColor && inside)
                            row.color[x] = sampler.Color(out height);

                        if (anyLevel && inside)
                            row.level[x] = (sbyte)(height > radius ? 1 : height < radius ? -1 : 0);
                    }

                    if (anyBiome && inside)
                        row.biome[x] = biomes.GetAtt(row.lat * Math.PI / 180d, lonRad[x + 1]).mapColor;
                }
            }
        }

        /// <summary> Samples the rows of all tiles on several threads, and hands them to the writer in order. </summary>
        sealed class MapThreads : IDisposable
        {
            readonly MapGenerator map;
            readonly List<Tile> tiles;
            readonly TileSampler[] samplers;
            readonly Thread[] threads;
            readonly int rowsPerTile;
            readonly long total;

            // Rows that are done, but still have to wait for an earlier one
            readonly MapRow[] ready;
            readonly object key = new object();
            long taken = 0;
            long delivered = 0;
            volatile bool stop = false;
            volatile Exception error = null;

            internal Exception Error { get { return error; } }
            internal bool Finished { get { foreach (Thread thread in threads) if (thread.IsAlive) return false; return true; } }
            internal double Progress { get { return (double)Interlocked.Read(ref delivered) / total; } }

            internal MapThreads(MapGenerator map, SamplerSet[] sets, List<Tile> tiles)
            {
                this.map = map;
                this.tiles = tiles;
                samplers = new TileSampler[tiles.Count];
                samplers[0] = new TileSampler(map, tiles[0]);
                rowsPerTile = samplers[0].rows;
                total = (long)rowsPerTile * tiles.Count;
                ready = new MapRow[sets.Length * 4];
                threads = new Thread[sets.Length];

                for (int i = 0; i < sets.Length; i++)
                {
                    SamplerSet set = sets[i];
                    threads[i] = new Thread(() => Work(set)) { IsBackground = true, Name = "SigmaCartographer " + i, Priority = System.Threading.ThreadPriority.BelowNormal };
                }

                foreach (Thread thread in threads) thread.Start();
            }

            void Work(SamplerSet set)
            {
                try
                {
                    while (!stop)
                    {
                        long number;
                        TileSampler samples;

                        lock (key)
                        {
                            // Don't get too far ahead of the slowest row
                            while (!stop && taken < total && taken >= delivered + ready.Length) Monitor.Wait(key, 100);
                            if (stop || taken >= total) return;

                            number = taken++;
                            int tile = (int)(number / rowsPerTile);
                            samples = samplers[tile] ?? (samplers[tile] = new TileSampler(map, tiles[tile]));
                        }

                        MapRow row = map.writer.GetRow();
                        samples.StartRow(row, (int)(number % rowsPerTile));

                        for (int x = samples.firstX; x < samples.lastX && !stop; x += 256)
                            samples.Sample(set.terrain, set.biomes, row, x, Math.Min(x + 256, samples.lastX));

                        lock (key)
                        {
                            ready[number % ready.Length] = row;
                            Deliver();
                            Monitor.PulseAll(key);
                        }
                    }
                }
                catch (Exception e)
                {
                    error = e;
                    stop = true;
                }
            }

            void Deliver()
            {
                while (!stop && delivered < total)
                {
                    int slot = (int)(delivered % ready.Length);
                    MapRow row = ready[slot];
                    if (row == null) return;

                    int tile = (int)(delivered / rowsPerTile);

                    if (delivered % rowsPerTile == 0)
                    {
                        while (!stop && !map.writer.TryStartTile(tiles[tile].path, tiles[tile].file)) StopOnError();
                        if (tile > 0) samplers[tile - 1] = null;
                    }

                    while (!stop && !map.writer.TryAdd(row)) StopOnError();

                    ready[slot] = null;
                    Interlocked.Increment(ref delivered);
                }

                StopOnError();
            }

            void StopOnError()
            {
                if (map.writer.Error == null) return;
                error = map.writer.Error;
                stop = true;
            }

            public void Dispose()
            {
                stop = true;
                foreach (Thread thread in threads) thread.Join(5000);
            }
        }

        double Latitude(int y, int width)
        {
            double lat = (y * 360d / width - s.LAToffset) % 180d - 90d;
            return lat < -90 ? lat + 180 : lat;
        }

        /// <summary> Finds the place of a tile once the whole map is flipped. </summary>
        int Flip(int n)
        {
            int columns = s.Columns;
            int column = n % columns;
            int row = n / columns;

            if (s.flipV) row = s.Rows - 1 - row;
            if (s.flipH) column = columns - 1 - column;

            return row * columns + column;
        }

        void WriteInfo(string path, Dictionary<string, int> numbers)
        {
            if (s.heightMap)
            {
                PQS pqs = s.body.pqsController;
                WriteInfo(path, "HeightMap/", numbers, new[]
                {
                    "HeightMap info",
                    "",
                    "Body = " + s.body.transform.name,
                    "deformity = " + pqs.radiusDelta,
                    "offset = " + (pqs.radiusMin - pqs.radius)
                });
            }

            if (s.vertexHeightMap16) WriteVertexHeightInfo(path, "VertexHeightMap16", numbers);
            if (s.vertexHeightMap24) WriteVertexHeightInfo(path, "VertexHeightMap24", numbers);

            if (s.biomeMap)
            {
                List<string> lines = new List<string> { "BiomeMap info", "", "Body = " + s.body.transform.name };
                foreach (CBAttributeMapSO.MapAttribute biome in s.body.BiomeMap.Attributes)
                    lines.Add("Biome =\t" + biome.name + "\t" + biome.mapColor);

                WriteInfo(path, "BiomeMap/", numbers, lines.ToArray());
            }
        }

        /// <summary> Ready to be pasted into the PQS of a Kopernicus config. </summary>
        void WriteVertexHeightInfo(string path, string mod, Dictionary<string, int> numbers)
        {
            string map = mod + "/";
            PQS pqs = s.body.pqsController;
            string file = writer.GetPath(path, map, "Tile0000.png", numbers[map]);

            WriteInfo(path, map, numbers, new[]
            {
                mod + " info",
                "",
                "Body = " + s.body.transform.name,
                "",
                "The map contains the complete terrain. Use it instead of the other mods that change the height, not together with them.",
                "",
                mod,
                "{",
                "    map = " + file.Substring(file.IndexOf("GameData/") + 9),
                "    offset = " + Utility.Print(pqs.radiusMin - pqs.radius),
                "    deformity = " + Utility.Print(pqs.radiusDelta),
                "    scaleDeformityByRadius = False",
                "    order = 10",
                "    enabled = True",
                "}"
            });
        }

        void WriteInfo(string path, string map, Dictionary<string, int> numbers, string[] lines)
        {
            string file = writer.GetPath(path, map, "Info.txt", numbers[map]);

            // More tiles or another zoom level for the same map don't need another copy
            if (File.Exists(file) && File.ReadAllLines(file).SequenceEqual(lines)) return;

            file = Utility.FreePath(file);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllLines(file, lines);
        }

        internal override void CleanUp()
        {
            threads?.Dispose();
            threads = null;
            sampler?.Close();
            writer?.Dispose();
            writer = null;

            foreach (MapSnapshot snapshot in snapshots.Values) UnityEngine.Object.Destroy(snapshot);
            snapshots.Clear();
        }
    }
}
