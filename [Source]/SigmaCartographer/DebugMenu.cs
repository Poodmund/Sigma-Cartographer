using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSP.UI.Screens.DebugToolbar;
using TMPro;
using UnityEngine;
using UnityEngine.UI;


namespace SigmaCartographerPlugin
{
    /// <summary> The page in the Alt+F12 menu. </summary>
    internal class DebugMenu : MonoBehaviour
    {
        internal const string lockID = "SigmaCartographer";
        internal const string screenName = "SigmaCartographer";

        static bool registered = false;

        /// <summary> Adds the page once KSP has added its own, so that it ends up below them. </summary>
        internal static IEnumerator Register()
        {
            // That can be as late as the first time that the menu is opened
            int misses = 0;

            for (int i = 1; !StockPagesReady() && misses < 5; i++)
            {
                yield return null;

                // Don't wait forever if another mod replaced the stock pages
                if (i % 30 == 0)
                {
                    DebugScreen menu = FindObjectOfType<DebugScreen>();
                    if (menu != null && menu.isShown) misses++;
                }
            }

            if (registered) yield break;
            registered = true;

            // The debug menu creates its own copy of this, the first time that the page is opened

            GameObject storage = new GameObject("SigmaCartographerPrefabs");
            storage.SetActive(false);
            DontDestroyOnLoad(storage);

            GameObject page = new GameObject(screenName, typeof(RectTransform));
            page.layer = LayerMask.NameToLayer("UI");
            page.transform.SetParent(storage.transform, false);
            UIBuilder.Stretch((RectTransform)page.transform);
            page.AddComponent<DebugMenu>();

            DebugScreen.AddContentScreen((KSP.UI.UITreeView.Item)null, screenName, "Sigma Cartographer", (RectTransform)page.transform);
        }

        static bool StockPagesReady()
        {
            DebugScreenSpawner spawner = DebugScreenSpawner.Instance;
            AddDebugScreens stock = spawner != null && spawner.screenPrefab != null ? spawner.screenPrefab.GetComponent<AddDebugScreens>() : null;
            AddDebugScreens.ScreenWrapper first = stock?.screens.FirstOrDefault(s => string.IsNullOrEmpty(s.parentName));
            return first != null && DebugScreen.GetItem(first.name) != null;
        }

        enum Tab { Maps, Render, Info, Saved }
        enum Format { Single, Tiles, Leaflet }

        const int minWidth = 128;
        const int maxWidth = 16384;
        const float labelWidth = 130;

        // The form keeps its values when the page is closed
        static Tab tab = Tab.Maps;
        static MapSettings maps;
        static Format format = Format.Single;
        static int level = 2;
        static int leafletTile = 1024;
        static int splitTile = 1024;
        static bool selectTiles = false;
        static RenderSettings render;
        static List<CelestialBody> mapBodies;
        static List<CelestialBody> renderBodies;
        static List<CelestialBody> infoBodies;
        static double definition = 0.5;

        readonly Dictionary<Tab, Button> tabs = new Dictionary<Tab, Button>();
        ScrollRect scroll;
        RectTransform content;
        TextMeshProUGUI summary;
        TextMeshProUGUI status;
        TextMeshProUGUI details;
        RectTransform bar;
        Button cancel;
        Button cancelAll;
        Button openFolder;
        GameObject popup;

        string notice = null;
        Color noticeColor;
        float noticeEnd;

        #region Layout

        void Awake()
        {
            CelestialBody start = FlightGlobals.currentMainBody;
            if (start == null || HighLogic.LoadedScene == GameScenes.MAINMENU) start = FlightGlobals.GetHomeBody();

            if (mapBodies == null) mapBodies = new List<CelestialBody> { start };
            if (renderBodies == null) renderBodies = new List<CelestialBody> { start };
            if (infoBodies == null) infoBodies = new List<CelestialBody> { start.pqsController != null ? start : FlightGlobals.GetHomeBody() };

            if (maps == null) maps = new MapSettings { body = start };
            if (render == null) render = new RenderSettings { body = start, texture = "satelliteMap", size = 1024 };

            VerticalLayoutGroup group = gameObject.AddComponent<VerticalLayoutGroup>();
            group.spacing = 4;
            group.padding = new RectOffset(4, 4, 4, 4);
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;

            LayoutElement layout = gameObject.AddComponent<LayoutElement>();
            layout.flexibleWidth = layout.flexibleHeight = 1;

            RectTransform row = UIBuilder.Row(transform, 28);
            AddTab(row, Tab.Maps, "Maps");
            AddTab(row, Tab.Render, "Render");
            AddTab(row, Tab.Info, "Body info");
            AddTab(row, Tab.Saved, "Settings");

            scroll = UIBuilder.Scroll(transform, out content);
            LayoutElement size = UIBuilder.Size(scroll, 0, 100);
            size.flexibleHeight = 1;

            CreateStatus();
            Show(tab);
        }

        void AddTab(Transform row, Tab target, string text)
        {
            tabs[target] = UIBuilder.Button(row, text, () => Show(target), 0, 28);
        }

        void Show(Tab target)
        {
            bool changed = tab != target;
            tab = target;

            foreach (KeyValuePair<Tab, Button> pair in tabs)
                UIBuilder.SetColor(pair.Value, pair.Key == tab ? UIBuilder.selectedColor : UIBuilder.buttonColor);

            Rebuild();
            if (changed) scroll.verticalNormalizedPosition = 1;
        }

        void Rebuild()
        {
            ClosePopup();
            InputLockManager.RemoveControlLock(lockID);
            Vector2 position = content.anchoredPosition;
            summary = null;
            UIBuilder.Clear(content);

            switch (tab)
            {
                case Tab.Maps: BuildMaps(); break;
                case Tab.Render: BuildRender(); break;
                case Tab.Info: BuildInfo(); break;
                case Tab.Saved: BuildSaved(); break;
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            content.anchoredPosition = position;
        }

        void OnDisable()
        {
            InputLockManager.RemoveControlLock(lockID);
            ClosePopup();
        }

        #endregion

        #region Maps

        void BuildMaps()
        {
            BodyPicker(FlightGlobals.Bodies, mapBodies, list => { mapBodies = list; maps.body = list[0]; Rebuild(); });

            // With several bodies, each of them gets the maps that it can have
            bool several = mapBodies.Count > 1;
            bool terrain = mapBodies.Any(b => b.pqsController != null);
            bool ocean = mapBodies.Any(b => b.pqsController != null && b.ocean);
            bool biomes = mapBodies.Any(b => b.BiomeMap != null);
            bool terrainBiomes = mapBodies.Any(b => b.pqsController != null && b.BiomeMap != null);

            if (!terrain)
                UIBuilder.Paragraph(content, biomes ? "Without a surface, only biomes can be exported." : "Without a surface or biomes, there is nothing to export. You can still render " + (several ? "these bodies." : "this body."));

            UIBuilder.Header(content, "Maps");
            Transform row = UIBuilder.Row(content);
            MapToggle(row, "Colour", maps.colorMap, v => maps.colorMap = v, terrain);
            MapToggle(row, "Height", maps.heightMap, v => maps.heightMap = v, terrain);
            MapToggle(row, "Biome", maps.biomeMap, v => maps.biomeMap = v, biomes);
            row = UIBuilder.Row(content);
            MapToggle(row, "Normal", maps.normalMap, v => maps.normalMap = v, terrain);
            MapToggle(row, "Slope", maps.slopeMap, v => maps.slopeMap = v, terrain);
            MapToggle(row, "Ocean", maps.oceanMap, v => maps.oceanMap = v, ocean);

            UIBuilder.Header(content, "Maps with shaded relief");
            row = UIBuilder.Row(content);
            MapToggle(row, "Colour", maps.satelliteMap, v => maps.satelliteMap = v, terrain);
            MapToggle(row, "Height", maps.satelliteHeight, v => maps.satelliteHeight = v, terrain);
            row = UIBuilder.Row(content);
            MapToggle(row, "Slope", maps.satelliteSlope, v => maps.satelliteSlope = v, terrain);
            MapToggle(row, "Biome", maps.satelliteBiome, v => maps.satelliteBiome = v, terrainBiomes);

            UIBuilder.Header(content, "For Kopernicus Expansion");
            row = UIBuilder.Row(content);
            UIBuilder.Toggle(row, "VertexHeightMap16", maps.vertexHeightMap16 && terrain, v => { maps.vertexHeightMap16 = v; Rebuild(); }, 0, terrain);
            UIBuilder.Toggle(row, "VertexHeightMap24", maps.vertexHeightMap24 && terrain, v => { maps.vertexHeightMap24 = v; Rebuild(); }, 0, terrain);
            if (maps.AnyVertexHeightMap && terrain)
                UIBuilder.Paragraph(content, "Height maps with 16 or 24 bits. Always a single image that fits the terrain system of the game. Info.txt has the config for it.");

            UIBuilder.Header(content, "Output");
            row = UIBuilder.Row(content);
            UIBuilder.Text(row, "Format", labelWidth);
            Choice(row, "Single image", format == Format.Single, () => SetFormat(Format.Single));
            Choice(row, "Tiles", format == Format.Tiles, () => SetFormat(Format.Tiles));
            Choice(row, "Leaflet", format == Format.Leaflet, () => SetFormat(Format.Leaflet));

            if (format == Format.Leaflet)
            {
                List<Option<int>> levels = new List<Option<int>>();
                for (int i = 0; i <= MapSettings.maxLevel; i++)
                    levels.Add(new Option<int>(LevelName(i), i));

                Picker("Zoom level", LevelName(level), levels, level, v => { level = v; Rebuild(); });
                Picker("Tile size", leafletTile + " x " + leafletTile, PowersOfTwo(256, 2048, 1), leafletTile, v => { leafletTile = v; Rebuild(); });
            }
            else
            {
                Picker("Map size", maps.width + " x " + maps.width / 2, PowersOfTwo(minWidth, maxWidth, 2), maps.width, v => { maps.width = v; Rebuild(); });

                if (format == Format.Tiles)
                {
                    splitTile = Math.Min(splitTile, maps.width / 2);
                    Picker("Tile size", splitTile + " x " + splitTile, PowersOfTwo(64, Math.Min(4096, maps.width / 2), 1), splitTile, v => { splitTile = v; Rebuild(); });
                }
            }

            row = UIBuilder.Row(content);
            UIBuilder.Text(row, "Bits per channel", labelWidth);
            Choice(row, "8", maps.bitDepth == 8, () => { maps.bitDepth = 8; Rebuild(); });
            Choice(row, "16", maps.bitDepth == 16, () => { maps.bitDepth = 16; Rebuild(); });
            if (maps.bitDepth == 16)
                UIBuilder.Paragraph(content, "Files are several times larger. Biome maps always have 8 bits, because their colours have to match exactly.");

            if (format != Format.Single)
            {
                row = UIBuilder.Row(content);
                UIBuilder.Text(row, "Export", labelWidth);
                Choice(row, "All tiles", !selectTiles, () => { selectTiles = false; Rebuild(); });
                Choice(row, "Some tiles", selectTiles, () => { selectTiles = true; Rebuild(); });

                if (selectTiles)
                    Field("Tiles", TileText(), ParseTiles, "for example 0, 3, 8-15");
            }

            Field("Export folder", maps.exportFolder, v => SetFolder(v, maps.body, f => maps.exportFolder = f), "optional, inside the folder of the body");
            summary = UIBuilder.Paragraph(content, "");

            UIBuilder.Header(content, "Appearance");
            row = UIBuilder.Row(content);
            UIBuilder.Toggle(row, "Show the ocean floor", maps.oceanFloor, v => { maps.oceanFloor = v; Rebuild(); }, 0, ocean);
            UIBuilder.Toggle(row, "Transparent land", maps.alpha, v => maps.alpha = v, 0, ocean && !maps.oceanFloor);
            if (ocean && several) OptionalColor("Ocean colour", maps.oceanColor, c => maps.oceanColor = c, "empty for each body's own");
            else if (ocean) ColorField("Ocean colour", maps.oceanColor ?? maps.OceanColor, c => maps.oceanColor = c);
            Number("Normal strength", maps.normalStrength, v => maps.normalStrength = (float)v);
            ColorField("Slope 0°", maps.slopeMin, c => maps.slopeMin = c);
            ColorField("Slope 90°", maps.slopeMax, c => maps.slopeMax = c);

            UIBuilder.Header(content, "Height colours (0 = lowest point, 1 = highest point)");
            for (int i = 0; i < maps.altitudeColor.Count; i++)
                AltitudeRow(i);

            row = UIBuilder.Row(content);
            UIBuilder.Button(row, "Add a colour", AddAltitude, 120);
            UIBuilder.Button(row, "Reset", () => { maps.altitudeColor = MapSettings.DefaultAltitudeColor(); Rebuild(); }, 80);

            UIBuilder.Header(content, "Position");
            UIBuilder.Paragraph(content, format == Format.Leaflet
                ? "Leaflet maps aren't flipped, and have 0° in the middle."
                : "By default, maps are flipped horizontally with a longitude offset of -90, like the textures of the game. Those with shaded relief keep 0° in the middle, with west on the left. Any other values apply to all maps: turn the flip off and use 0 to get west on the left everywhere.");
            Number("Latitude offset", maps.LAToffset, v => maps.LAToffset = v);
            Number("Longitude offset", maps.LONoffset, v => maps.LONoffset = v);
            row = UIBuilder.Row(content);
            UIBuilder.Toggle(row, "Flip horizontally", maps.flipH, v => maps.flipH = v);
            UIBuilder.Toggle(row, "Flip vertically", maps.flipV, v => maps.flipV = v);

            Actions("Export maps", CreateMaps);
            UpdateSummary();
        }

        void SetFormat(Format value)
        {
            // Leaflet has other defaults. Keep the position if it was changed by hand.
            if (maps.HasDefaultPosition(format == Format.Leaflet)) maps.SetDefaultPosition(value == Format.Leaflet);
            format = value;
            Rebuild();
        }

        MapSettings CurrentMaps(CelestialBody body)
        {
            MapSettings settings = maps.Clone();
            settings.body = body;

            switch (format)
            {
                case Format.Single:
                    settings.tile = settings.width;
                    break;
                case Format.Tiles:
                    settings.tile = splitTile;
                    break;
                case Format.Leaflet:
                    settings.level = level;
                    settings.tile = leafletTile;
                    settings.leaflet = true;
                    break;
            }

            if (format == Format.Single || !selectTiles)
            {
                settings.printTile.Clear();
                settings.printFrom = settings.printTo = null;
            }

            return settings;
        }

        List<Job> CreateMaps(List<string> skipped)
        {
            List<Job> jobs = new List<Job>();

            foreach (CelestialBody body in mapBodies)
            {
                MapSettings settings = CurrentMaps(body);
                MapSettings available = settings.Clone();
                available.RemoveUnavailable();

                if (available.Any) jobs.Add(MapGenerator.Create(settings));
                else skipped.Add(Utility.DisplayName(body));
            }

            if (jobs.Count == 0) Notice("Choose at least one map that " + (mapBodies.Count > 1 ? "these bodies have." : skipped[0] + " has."), true);
            return jobs;
        }

        void UpdateSummary()
        {
            if (summary == null) return;

            MapSettings settings = CurrentMaps(mapBodies[0]);
            string text = "Total size " + settings.Width + " x " + settings.Width / 2;

            if (format != Format.Single)
            {
                int total = settings.Columns * settings.Rows;
                int count = 0;
                for (int i = 0; i < total; i++)
                    if (settings.Print(i)) count++;

                text += ", " + count + (count == total ? "" : " of " + total) + " tiles of " + settings.Tile + " x " + settings.TileHeight + " for each map";
                text += " (" + settings.Columns + " across, " + settings.Rows + " down)";
            }

            if (mapBodies.Count > 1) text += ", for " + mapBodies.Count + " bodies";

            TimeSpan? time = TimeSpan.Zero;
            foreach (CelestialBody body in mapBodies) time += MapGenerator.Guess(CurrentMaps(body));

            if (time != null) text += ". " + (mapBodies.Count > 1 ? "Full maps take about " : "A full map takes about ") + JobRunner.Format(time.Value) + (mapBodies.Count > 1 ? " in total" : "");
            else if (settings.Width >= 8192) text += ". This can take a long time";

            summary.text = text + ".";
        }

        void MapToggle(Transform row, string text, bool value, Action<bool> set, bool enabled)
        {
            UIBuilder.Toggle(row, text, value && enabled, v => { set(v); UpdateSummary(); }, 0, enabled);
        }

        static string LevelName(int i)
        {
            int columns = 2 << i;
            return i + "  (" + columns + " x " + columns / 2 + " tiles)";
        }

        static List<Option<int>> PowersOfTwo(int from, int to, int ratio)
        {
            List<Option<int>> options = new List<Option<int>>();
            for (int i = from; i <= to; i *= 2)
                options.Add(new Option<int>(i + " x " + i / ratio, i));
            return options;
        }

        string TileText()
        {
            // Show numbers in a row as a range
            List<int> list = maps.printTile.Distinct().OrderBy(i => i).ToList();
            List<string> parts = new List<string>();

            for (int i = 0; i < list.Count; i++)
            {
                int start = i;
                while (i + 1 < list.Count && list[i + 1] == list[i] + 1) i++;
                parts.Add(start == i ? list[i].ToString() : list[start] + "-" + list[i]);
            }

            return string.Join(", ", parts.ToArray());
        }

        bool ParseTiles(string text)
        {
            const int limit = 200000;
            List<int> list = new List<int>();

            foreach (string part in text.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] ends = part.Split('-');
                int to = 0;

                bool valid = ends.Length <= 2 && int.TryParse(ends[0], out int from) & int.TryParse(ends[ends.Length - 1], out to) && from >= 0 && to >= from && to < limit;
                if (!valid)
                {
                    Notice("Tiles have to look like 0, 3, 8-15.", true);
                    return false;
                }

                for (int i = int.Parse(ends[0]); i <= to; i++) list.Add(i);
            }

            maps.printTile = list;
            UpdateSummary();
            return true;
        }

        void AltitudeRow(int i)
        {
            KeyValuePair<double, Color> pair = maps.altitudeColor[i];
            Transform row = UIBuilder.Row(content);

            UIBuilder.Text(row, "Height", 50);
            UIBuilder.Input(row, Utility.Print(pair.Key), text =>
            {
                if (!TryParse.Double(text, out double value)) return NotANumber(text);
                maps.altitudeColor[i] = new KeyValuePair<double, Color>(value, maps.altitudeColor[i].Value);

                List<KeyValuePair<double, Color>> sorted = maps.altitudeColor.OrderBy(p => p.Key).ToList();
                if (!sorted.SequenceEqual(maps.altitudeColor)) RebuildLater();
                maps.altitudeColor = sorted;
                return true;
            }, 74);

            ColorInput(row, pair.Value, c => maps.altitudeColor[i] = new KeyValuePair<double, Color>(maps.altitudeColor[i].Key, c));

            Button remove = UIBuilder.Button(row, "Remove", () => { maps.altitudeColor.RemoveAt(i); Rebuild(); }, 70);
            UIBuilder.SetEnabled(remove, maps.altitudeColor.Count > 1);
        }

        void AddAltitude()
        {
            // Put it in the middle of the last two, where it doesn't change the result yet
            List<KeyValuePair<double, Color>> list = maps.altitudeColor;
            KeyValuePair<double, Color> last = list[list.Count - 1];

            if (list.Count == 1)
            {
                list.Add(new KeyValuePair<double, Color>(last.Key + 1, last.Value));
            }
            else
            {
                KeyValuePair<double, Color> before = list[list.Count - 2];
                list.Insert(list.Count - 1, new KeyValuePair<double, Color>((before.Key + last.Key) / 2, Color.Lerp(before.Value, last.Value, 0.5f)));
            }

            Rebuild();
        }

        #endregion

        #region Render

        static readonly Dictionary<string, string> textureNames = new Dictionary<string, string>
        {
            { "INTERNAL/satelliteMap", "Planet as seen in the game" },
            { "INTERNAL/colorMap", "Planet as seen in the game, without relief" },
            { "INTERNAL/satelliteBiome", "Game's biome map" },
            { "INTERNAL/biomeMap", "Game's biome map, without relief" },
            { "colorMap", "Colour map" },
            { "satelliteMap", "Colour map with relief" },
            { "heightMap", "Height map" },
            { "satelliteHeight", "Height map with relief" },
            { "slopeMap", "Slope map" },
            { "satelliteSlope", "Slope map with relief" },
            { "normalMap", "Normal map" },
            { "oceanMap", "Ocean map" },
            { "biomeMap", "Biome map" },
            { "satelliteBiome", "Biome map with relief" }
        };

        void BuildRender()
        {
            BodyPicker(FlightGlobals.Bodies, renderBodies, list => { renderBodies = list; render.body = list[0]; Rebuild(); });
            CheckTexture();

            List<Option<string>> textures = Textures();
            bool custom = render.texture.StartsWith("FILEPATH/");
            textures.Add(new Option<string>("Another texture...", "FILEPATH/"));
            Picker("Texture", custom ? "Another texture" : textureNames[render.texture], textures, custom ? "FILEPATH/" : render.texture, v => { render.texture = v; Rebuild(); });

            if (custom)
                Field("Texture name", render.texture.Substring(9), v => { render.texture = "FILEPATH/" + v; return true; }, "a loaded texture, such as MyMod/Textures/Planet");

            UIBuilder.Header(content, "Picture");
            Picker("Size", render.size + " x " + render.size, PowersOfTwo(128, 8192, 1), render.size, v => { render.size = v; Rebuild(); });
            if (render.NeedsMap)
            {
                List<Option<int>> widths = PowersOfTwo(minWidth, maxWidth, 2);
                widths.Insert(0, new Option<int>("Same as the picture", 0));
                Picker("Map size", render.mapWidth == null ? "Same as the picture" : render.mapWidth + " x " + render.mapWidth / 2, widths, render.mapWidth ?? 0, v => { render.mapWidth = v == 0 ? (int?)null : v; Rebuild(); });
            }
            Field("Name", render.name, v => SetFolder(v, render.body, f => render.name = f), "optional, gives this render its own folder");
            Field("Export folder", render.exportFolder, v => SetFolder(v, render.body, f => render.exportFolder = f), "optional, inside the folder of the body");
            ColorField("Background", render.background, c => render.background = c);

            UIBuilder.Header(content, "View and light");
            Number("Latitude", render.LAToffset, v => render.LAToffset = v);
            Number("Longitude", render.LONoffset, v => render.LONoffset = v);
            Number("Light latitude", render.lightLAT, v => render.lightLAT = v);
            Number("Light longitude", render.lightLON, v => render.lightLON = v);
            UIBuilder.Toggle(UIBuilder.Row(content), "Unlit (no day and night)", render.unlit, v => render.unlit = v);

            UIBuilder.Header(content, "Material (leave empty to keep the planet's own)");
            OptionalColor("Colour", render.color, c => render.color = c);
            OptionalColor("Specular colour", render.specColor, c => render.specColor = c);
            Field("Shininess", render.shininess == null ? "" : Utility.Print(render.shininess.Value), text =>
            {
                if (text == "") { render.shininess = null; return true; }
                if (!TryParse.Float(text, out float value)) return NotANumber(text);
                render.shininess = value;
                return true;
            });

            if (render.NeedsMap)
            {
                bool ocean = renderBodies.Any(b => b.ocean);
                UIBuilder.Header(content, "Map");
                UIBuilder.Toggle(UIBuilder.Row(content), "Show the ocean floor", render.map.oceanFloor, v => render.map.oceanFloor = v, 0, ocean);
                Number("Normal strength", render.map.normalStrength, v => render.map.normalStrength = (float)v);
                UIBuilder.Button(UIBuilder.Row(content), "Copy the colours from the Maps tab", CopyLook, 260);
            }

            Actions("Render", CreateRender);
        }

        List<Option<string>> Textures()
        {
            return RenderSettings.stock.Concat(RenderSettings.maps).Where(t => renderBodies.Any(b => HasTexture(b, t))).Select(t => new Option<string>(textureNames[t], t)).ToList();
        }

        static bool HasTexture(CelestialBody body, string texture)
        {
            if (texture.StartsWith("FILEPATH/")) return true;
            if (!texture.StartsWith("INTERNAL/") && texture != "biomeMap" && body.pqsController == null) return false;
            if (texture.IndexOf("biome", StringComparison.OrdinalIgnoreCase) >= 0 && body.BiomeMap == null) return false;
            return texture != "oceanMap" || body.ocean;
        }

        void CheckTexture()
        {
            if (!render.texture.StartsWith("FILEPATH/") && Textures().All(t => t.value != render.texture))
                render.texture = "INTERNAL/satelliteMap";
        }

        void CopyLook()
        {
            render.map = maps.Clone();
            Rebuild();
            Notice("Copied the ocean, slope and height colours.", false);
        }

        List<Job> CreateRender(List<string> skipped)
        {
            List<Job> jobs = new List<Job>();

            if (render.texture == "FILEPATH/")
            {
                Notice("Enter the name of the texture first.", true);
                return jobs;
            }

            foreach (CelestialBody body in renderBodies)
            {
                if (!HasTexture(body, render.texture))
                {
                    skipped.Add(Utility.DisplayName(body));
                    continue;
                }

                // Reading it back from the config also makes a copy, so that the form can be changed while the job waits
                RenderSettings settings = RenderSettings.FromNode(render.ToNode());
                settings.body = settings.map.body = body;
                jobs.Add(new PlanetRenderer(settings));
            }

            return jobs;
        }

        #endregion

        #region Info

        void BuildInfo()
        {
            UIBuilder.Paragraph(content, "Finds the highest and lowest points, the average elevation and how much of the body is under water. The result goes into Info.txt.");
            BodyPicker(BodiesWithSurface(), infoBodies, list => { infoBodies = list; Rebuild(); });

            List<Option<double>> definitions = new[] { 2, 1, 0.5, 0.25, 0.1, 0.05 }.Select(d => new Option<double>("every " + Utility.Print(d) + "°", d)).ToList();
            Picker("Samples", "every " + Utility.Print(definition) + "°", definitions, definition, v => { definition = v; Rebuild(); });

            Actions("Measure", CreateInfo);
        }

        static List<CelestialBody> BodiesWithSurface()
        {
            return FlightGlobals.Bodies.Where(b => b.pqsController != null).ToList();
        }

        List<Job> CreateInfo(List<string> skipped)
        {
            // A saved job for all bodies also covers those of planet packs that are installed later
            bool all = infoBodies.Count > 1 && infoBodies.Count == BodiesWithSurface().Count;
            return new List<Job> { new BodyInfo(all ? new string[0] : infoBodies.Select(b => b.transform.name), definition) };
        }

        #endregion

        #region Saved jobs

        void BuildSaved()
        {
            UIBuilder.Header(content, "Options");
            UIBuilder.Toggle(UIBuilder.Row(content), "Use several processor cores for bodies that allow it", UserSettings.UseCores, v => UserSettings.UseCores = v);
            UIBuilder.Toggle(UIBuilder.Row(content), "Run the saved jobs automatically at the main menu, each time KSP starts", UserSettings.AutoRun, v => UserSettings.AutoRun = v);

            ConfigNode settings = UserSettings.Read();
            int count = 0;

            UIBuilder.Header(content, "Saved jobs (Settings.cfg)");

            foreach (string type in UserSettings.jobNodes)
            {
                ConfigNode[] nodes = settings.GetNodes(type);

                for (int i = 0; i < nodes.Length; i++)
                {
                    ConfigNode node = nodes[i];
                    int index = i;
                    string name = type;
                    count++;

                    Transform row = UIBuilder.Row(content);
                    UIBuilder.Text(row, Job.FromNode(node).title);
                    UIBuilder.Button(row, "Run", () => Enqueue(Job.FromNode(node)), 60);
                    UIBuilder.Button(row, "Remove", () => RemoveJob(name, index, node.ToString()), 70);
                }
            }

            if (count == 0)
                UIBuilder.Paragraph(content, "There are none yet. Set one up in another tab and choose \"Save for later\".");

            Transform buttons = UIBuilder.Row(content, 30);
            Button all = UIBuilder.Button(buttons, "Run all", () => { foreach (Job job in Job.FromSettings(UserSettings.Read())) Enqueue(job); }, 120, 30);
            UIBuilder.SetEnabled(all, count > 0);
            UIBuilder.Button(buttons, "Reload the file", Rebuild, 120, 30);
        }

        void RemoveJob(string type, int index, string text)
        {
            bool removed = false;

            UserSettings.Change(settings =>
            {
                // Only if the file still has the same job in the same place
                ConfigNode[] nodes = settings.GetNodes(type);
                if (index >= nodes.Length || nodes[index].ToString() != text) return;

                settings.nodes.Remove(nodes[index]);
                removed = true;
            });

            Rebuild();
            if (!removed) Notice("Settings.cfg has changed, so nothing was removed. This is the new list.", true);
        }

        #endregion

        #region Parts of the form

        static string BodyName(CelestialBody body)
        {
            string name = Utility.DisplayName(body);
            return name == body.name ? name : name + "  (" + body.name + ")";
        }

        static string BodyNames(ICollection<CelestialBody> all, List<CelestialBody> selected)
        {
            if (selected.Count == 1) return BodyName(selected[0]);
            if (selected.Count == all.Count) return "All " + all.Count + " bodies";
            return selected.Count + " bodies: " + string.Join(", ", selected.Select(Utility.DisplayName).ToArray());
        }

        void BodyPicker(ICollection<CelestialBody> all, List<CelestialBody> selected, Action<List<CelestialBody>> onSelect)
        {
            Transform row = UIBuilder.Row(content);
            UIBuilder.Text(row, "Bodies", labelWidth);
            PickerButton(row, BodyNames(all, selected), () => OpenBodyPopup(all, selected, onSelect));
        }

        void Picker<T>(string label, string text, List<Option<T>> options, T selected, Action<T> onSelect)
        {
            Transform row = UIBuilder.Row(content);
            UIBuilder.Text(row, label, labelWidth);
            PickerButton(row, text, () => OpenPopup(label, options, selected, onSelect));
        }

        static void PickerButton(Transform row, string text, Action onClick)
        {
            Button button = UIBuilder.Button(row, text, onClick);
            UIBuilder.SetColor(button, UIBuilder.fieldColor);
            button.GetComponentInChildren<TextMeshProUGUI>().alignment = TextAlignmentOptions.MidlineLeft;

            TextMeshProUGUI arrow = UIBuilder.Text(button.transform, "...");
            arrow.alignment = TextAlignmentOptions.MidlineRight;
            UIBuilder.Stretch(arrow.rectTransform, 0, 0, 8, 0);
            UIBuilder.Stretch(button.GetComponentInChildren<TextMeshProUGUI>().rectTransform, 6, 0, 24, 0);
        }

        /// <summary> Creates an empty popup. A click next to it does the same as its button. </summary>
        ScrollRect CreatePopup(string title, string button, Action onClose, out RectTransform header, out RectTransform items)
        {
            ClosePopup();

            RectTransform cover = UIBuilder.Create("Popup", transform);
            cover.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            UIBuilder.Stretch(cover);
            UIBuilder.Panel(cover, new Color(0, 0, 0, 0.6f));
            Button close = cover.gameObject.AddComponent<Button>();
            close.transition = Selectable.Transition.None;
            close.navigation = new Navigation { mode = Navigation.Mode.None };
            close.onClick.AddListener(() => onClose());
            popup = cover.gameObject;

            RectTransform window = UIBuilder.Column("Window", cover, 4, 8);
            window.anchorMin = new Vector2(0.5f, 0);
            window.anchorMax = new Vector2(0.5f, 1);
            window.sizeDelta = new Vector2(320, -40);
            window.anchoredPosition = Vector2.zero;
            UIBuilder.Panel(window, new Color(0.15f, 0.17f, 0.19f, 1));

            header = UIBuilder.Row(window);
            UIBuilder.Text(header, title).fontStyle = FontStyles.Bold;
            Button done = UIBuilder.Button(header, button, onClose, 60);
            UIBuilder.SetColor(done, UIBuilder.selectedColor);

            ScrollRect list = UIBuilder.Scroll(window, out items);
            UIBuilder.Size(list, 0, 60).flexibleHeight = 1;
            return list;
        }

        void OpenPopup<T>(string title, List<Option<T>> options, T selected, Action<T> onSelect)
        {
            ScrollRect list = CreatePopup(title, "Close", ClosePopup, out RectTransform _, out RectTransform items);

            int current = 0;
            for (int i = 0; i < options.Count; i++)
            {
                Option<T> option = options[i];
                bool isSelected = EqualityComparer<T>.Default.Equals(option.value, selected);
                if (isSelected) current = i;

                Button button = UIBuilder.Button(items, option.text, () => { ClosePopup(); onSelect(option.value); });
                UIBuilder.SetColor(button, isSelected ? UIBuilder.selectedColor : UIBuilder.buttonColor);
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)popup.transform);
            if (options.Count > 1) list.verticalNormalizedPosition = 1 - (float)current / (options.Count - 1);
        }

        void OpenBodyPopup(ICollection<CelestialBody> all, List<CelestialBody> selected, Action<List<CelestialBody>> onSelect)
        {
            Dictionary<CelestialBody, Toggle> toggles = new Dictionary<CelestialBody, Toggle>();

            ScrollRect list = CreatePopup("Bodies", "Done", () =>
            {
                List<CelestialBody> result = all.Where(b => toggles[b].isOn).ToList();
                ClosePopup();

                if (result.Count > 0) onSelect(result);
                else Notice("At least one body has to be selected, so nothing was changed.", true);
            }, out RectTransform header, out RectTransform items);

            Action<bool> setAll = value => { foreach (Toggle toggle in toggles.Values) toggle.isOn = value; };
            UIBuilder.Button(header, "All", () => setAll(true), 44).transform.SetSiblingIndex(1);
            UIBuilder.Button(header, "None", () => setAll(false), 50).transform.SetSiblingIndex(2);

            int current = -1;
            foreach (CelestialBody body in all)
            {
                if (current < 0 && selected.Contains(body)) current = toggles.Count;
                toggles[body] = UIBuilder.Toggle(items, BodyName(body), selected.Contains(body), v => { });
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)popup.transform);
            if (all.Count > 1) list.verticalNormalizedPosition = 1 - (float)Math.Max(0, current) / (all.Count - 1);
        }

        void ClosePopup()
        {
            if (popup != null) Destroy(popup);
            popup = null;
        }

        void Choice(Transform row, string text, bool selected, Action onClick)
        {
            Button button = UIBuilder.Button(row, text, onClick);
            UIBuilder.SetColor(button, selected ? UIBuilder.selectedColor : UIBuilder.buttonColor);
        }

        TMP_InputField Field(string label, string value, Func<string, bool> accept, string hint = null)
        {
            Transform row = UIBuilder.Row(content);
            UIBuilder.Text(row, label, labelWidth);
            return UIBuilder.Input(row, value, accept, 0, hint);
        }

        void Number(string label, double value, Action<double> set)
        {
            Field(label, Utility.Print(value), text =>
            {
                if (!TryParse.Double(text, out double number)) return NotANumber(text);
                set(number);
                return true;
            });
        }

        void Number(string label, float value, Action<double> set)
        {
            // Going through double would show 0.1 as 0.100000001
            Number(label, double.Parse(Utility.Print(value), System.Globalization.CultureInfo.InvariantCulture), set);
        }

        bool NotANumber(string text)
        {
            Notice("'" + text + "' isn't a number.", true);
            return false;
        }

        void ColorField(string label, Color color, Action<Color> set)
        {
            Transform row = UIBuilder.Row(content);
            UIBuilder.Text(row, label, labelWidth);
            ColorInput(row, color, set);
        }

        void ColorInput(Transform row, Color color, Action<Color> set)
        {
            Image swatch = null;

            UIBuilder.Input(row, Utility.PrintShort(color), text =>
            {
                if (!TryParse.Color(text, out Color value)) return NotAColor();
                set(value);
                swatch.color = value;
                return true;
            }, 0, "red, green, blue");

            swatch = Swatch(row, color);
        }

        void OptionalColor(string label, Color? color, Action<Color?> set, string hint = "red, green, blue")
        {
            Transform row = UIBuilder.Row(content);
            UIBuilder.Text(row, label, labelWidth);
            Image swatch = null;

            UIBuilder.Input(row, color == null ? "" : Utility.PrintShort(color.Value), text =>
            {
                Color? value = null;
                if (text != "" && !TryParse.Color(text, out value)) return NotAColor();
                set(value);
                swatch.color = value ?? Color.clear;
                return true;
            }, 0, hint);

            swatch = Swatch(row, color ?? Color.clear);
        }

        static Image Swatch(Transform row, Color color)
        {
            RectTransform frame = UIBuilder.Create("Swatch", row);
            UIBuilder.Size(frame, 36, UIBuilder.rowHeight);
            UIBuilder.Panel(frame, UIBuilder.fieldColor).raycastTarget = false;

            RectTransform item = UIBuilder.Create("Color", frame);
            UIBuilder.Stretch(item, 2, 2, 2, 2);
            Image image = UIBuilder.Panel(item, color);
            image.raycastTarget = false;
            return image;
        }

        bool NotAColor()
        {
            Notice("Colours need three numbers from 0 to 1, such as 0.1, 0.5, 1.", true);
            return false;
        }

        bool SetFolder(string text, CelestialBody body, Action<string> set)
        {
            text = text.Replace('\\', '/').Trim('/');

            if (text != "" && !TryParse.Path(text, body, out string _))
            {
                Notice("'" + text + "' can't be used as a folder.", true);
                return false;
            }

            set(text);
            return true;
        }

        /// <param name="create"> Returns a job for each body, and adds the names of those that can't have one to the list. </param>
        void Actions(string label, Func<List<string>, List<Job>> create)
        {
            RectTransform space = UIBuilder.Create("Space", content);
            UIBuilder.Size(space, 0, 6);

            Transform row = UIBuilder.Row(content, 30);
            Button start = UIBuilder.Button(row, label, () => Submit(create, false), 0, 30);
            UIBuilder.SetColor(start, UIBuilder.selectedColor);
            UIBuilder.Button(row, "Save for later", () => Submit(create, true), 0, 30);
        }

        void Submit(Func<List<string>, List<Job>> create, bool save)
        {
            List<string> skipped = new List<string>();
            List<Job> jobs = create(skipped);
            if (jobs.Count == 0) return;

            bool busy = JobRunner.Instance.Busy;

            if (save)
                UserSettings.Change(settings => { foreach (Job job in jobs) settings.AddNode(job.ToNode()); });
            else
                foreach (Job job in jobs) JobRunner.Instance.Add(job);

            string text = jobs.Count == 1 ? jobs[0].title : jobs.Count + " jobs";
            if (skipped.Count > 0) text += ", but not " + string.Join(", ", skipped.ToArray()) + " (not available)";

            if (save) Notice("Saved to Settings.cfg: " + text, false);
            else if (busy || jobs.Count > 1 || skipped.Count > 0) Notice("Added to the queue: " + text, false);
        }

        void Enqueue(Job job)
        {
            bool busy = JobRunner.Instance.Busy;
            JobRunner.Instance.Add(job);
            if (busy) Notice("Added to the queue: " + job.title, false);
        }

        #endregion

        #region Status

        void CreateStatus()
        {
            RectTransform panel = UIBuilder.Column("Status", transform, 3, 6);
            UIBuilder.Panel(panel, new Color(0, 0, 0, 0.35f));

            status = UIBuilder.Text(panel, "", 0, 18);

            RectTransform track = UIBuilder.Create("Progress", panel);
            UIBuilder.Panel(track, UIBuilder.fieldColor);
            UIBuilder.Size(track, 0, 8);
            bar = UIBuilder.Create("Bar", track);
            UIBuilder.Stretch(bar);
            UIBuilder.Panel(bar, UIBuilder.accentColor);

            details = UIBuilder.Text(panel, "", 0, 18);
            details.color = UIBuilder.mutedColor;

            Transform row = UIBuilder.Row(panel);
            UIBuilder.Text(row, "Speed", 38);
            SpeedButtons(row);
            openFolder = UIBuilder.Button(row, "Open folder", OpenFolder);
            cancel = UIBuilder.Button(row, "Cancel", () => JobRunner.Instance.Cancel(), 58);
            cancelAll = UIBuilder.Button(row, "Cancel all", () => JobRunner.Instance.CancelAll(), 78);
        }

        readonly List<KeyValuePair<int, Button>> speeds = new List<KeyValuePair<int, Button>>();

        void SpeedButtons(Transform row)
        {
            speeds.Add(new KeyValuePair<int, Button>(15, UIBuilder.Button(row, "Smooth", () => SetSpeed(15), 62)));
            speeds.Add(new KeyValuePair<int, Button>(50, UIBuilder.Button(row, "Normal", () => SetSpeed(50), 62)));
            speeds.Add(new KeyValuePair<int, Button>(250, UIBuilder.Button(row, "Fast", () => SetSpeed(250), 44)));
            ShowSpeed();
        }

        void SetSpeed(int milliseconds)
        {
            UserSettings.FrameTime = milliseconds;
            ShowSpeed();
            Notice(milliseconds == 15 ? "Exports leave most of the time to the game." : milliseconds == 50 ? "Exports use most of the time, the game stays usable." : "Exports use nearly all of the time, the game will stutter.", false);
        }

        int shownSpeed;

        void ShowSpeed()
        {
            shownSpeed = UserSettings.FrameTime;

            foreach (KeyValuePair<int, Button> pair in speeds)
                UIBuilder.SetColor(pair.Value, pair.Key == shownSpeed ? UIBuilder.selectedColor : UIBuilder.buttonColor);
        }

        void OpenFolder()
        {
            JobRunner runner = JobRunner.Instance;
            string path = runner.LastFolder;

            if (path == null || !Directory.Exists(path)) path = UserSettings.Folder + "PluginData/";
            if (!Directory.Exists(path)) path = UserSettings.Folder;

            Application.OpenURL("file:///" + Path.GetFullPath(path).Replace('\\', '/').Replace(" ", "%20"));
        }

        void Notice(string text, bool error)
        {
            notice = text;
            noticeColor = error ? UIBuilder.errorColor : UIBuilder.accentColor;
            noticeEnd = Time.realtimeSinceStartup + 6;
        }

        bool rebuild = false;

        /// <summary> For changes made by a text field, which can't be destroyed while it's still working. </summary>
        void RebuildLater()
        {
            rebuild = true;
        }

        void Update()
        {
            if (rebuild)
            {
                rebuild = false;
                Rebuild();
            }

            if (shownSpeed != UserSettings.FrameTime) ShowSpeed();

            JobRunner runner = JobRunner.Instance;
            Job job = runner.Current;

            status.text = job != null ? job.title : runner.Message;
            bar.anchorMax = new Vector2(job != null ? Mathf.Clamp01((float)job.progress) : 0, 1);

            if (notice != null && Time.realtimeSinceStartup < noticeEnd)
            {
                details.text = notice;
                details.color = noticeColor;
            }
            else
            {
                string text = "";

                if (job != null)
                {
                    text = (job.progress * 100).ToString("F1") + "%, " + JobRunner.Format(runner.Elapsed) + " so far";
                    TimeSpan? remaining = runner.Remaining;
                    if (remaining != null) text += ", about " + JobRunner.Format(remaining.Value) + " left";
                }

                if (runner.Waiting > 0) text += (text == "" ? "" : ", ") + runner.Waiting + " waiting";

                details.text = text;
                details.color = UIBuilder.mutedColor;
            }

            if (cancel.interactable != (job != null)) UIBuilder.SetEnabled(cancel, job != null);
            if (cancelAll.interactable != runner.Busy) UIBuilder.SetEnabled(cancelAll, runner.Busy);
        }

        #endregion
    }
}
