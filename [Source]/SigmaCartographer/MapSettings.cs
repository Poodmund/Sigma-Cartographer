using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    /// <summary> Everything a 'Maps' node can hold. </summary>
    internal class MapSettings
    {
        internal const int maxLevel = 8;

        // Maps
        internal bool heightMap = false;
        internal bool normalMap = false;
        internal bool slopeMap = false;
        internal bool colorMap = true;
        internal bool oceanMap = false;
        internal bool biomeMap = false;
        internal bool satelliteHeight = false;
        internal bool satelliteSlope = false;
        internal bool satelliteMap = false;
        internal bool satelliteBiome = false;
        internal bool vertexHeightMap16 = false;
        internal bool vertexHeightMap24 = false;

        // Output
        internal CelestialBody body;
        internal int width = 2048;
        internal int tile = 1024;
        internal int? level = null;
        internal string exportFolder = "";
        internal bool leaflet = false;
        internal int bitDepth = 8;
        internal bool flipV = false;
        internal bool flipH = true;
        internal List<int> printTile = new List<int>();
        internal int? printFrom = null;
        internal int? printTo = null;

        // Look
        internal bool alpha = false;
        internal bool oceanFloor = true;
        internal Color? oceanColor = null;
        internal double LAToffset = 0;
        internal double LONoffset = textureOffset;
        internal List<KeyValuePair<double, Color>> altitudeColor = DefaultAltitudeColor();
        internal float normalStrength = 1;
        internal Color slopeMin = DefaultSlopeMin;
        internal Color slopeMax = DefaultSlopeMax;

        // Together with a horizontal flip, this lines the maps up with the textures of the game
        const double textureOffset = -90;

        /// <summary> A flip alone ends up one pixel away from where the game reads its textures. Renders do without, because they wrap the map around a mesh. </summary>
        internal bool alignFlip = true;

        internal int FlipShift { get { return flipH && alignFlip ? 1 : 0; } }

        /// <summary> Like the textures of the game, except for Leaflet: that needs west on the left. </summary>
        internal void SetDefaultPosition(bool forLeaflet)
        {
            flipH = !forLeaflet;
            LONoffset = forLeaflet ? 0 : textureOffset;
        }

        internal bool HasDefaultPosition(bool forLeaflet)
        {
            return flipH == !forLeaflet && LONoffset == (forLeaflet ? 0 : textureOffset);
        }

        internal static Color DefaultSlopeMin { get { return new Color(0.2f, 0.3f, 0.4f); } }
        internal static Color DefaultSlopeMax { get { return new Color(0.9f, 0.6f, 0.5f); } }

        internal static List<KeyValuePair<double, Color>> DefaultAltitudeColor()
        {
            return new List<KeyValuePair<double, Color>>
            {
                new KeyValuePair<double, Color>(0, Color.black),
                new KeyValuePair<double, Color>(1, Color.white)
            };
        }

        internal bool AnyTerrain
        {
            get { return heightMap || normalMap || slopeMap || colorMap || oceanMap || AnyVertexHeightMap || AnySatellite; }
        }

        internal bool AnySatellite
        {
            get { return satelliteHeight || satelliteSlope || satelliteMap || satelliteBiome; }
        }

        internal bool AnyVertexHeightMap
        {
            get { return vertexHeightMap16 || vertexHeightMap24; }
        }

        internal bool Any
        {
            get { return AnyTerrain || biomeMap; }
        }

        internal Color OceanColor
        {
            get { return oceanColor ?? body.pqsController?.mapOceanColor ?? new Color(0.1f, 0.1f, 0.2f, 1f); }
        }

        // The size of the output, once the zoom level and the limits of the tiles are taken into account
        internal int Width { get { return level == null ? Math.Max(2, width) : Tile * 2 << level.Value; } }
        internal int Tile { get { return level == null ? Mathf.Clamp(tile, 1, Math.Max(2, width)) : Math.Max(1, tile); } }
        internal int TileHeight { get { return Math.Min(Tile, Width / 2); } }
        internal int Columns { get { return (Width + Tile - 1) / Tile; } }
        internal int Rows { get { return Math.Max(1, Width / 2 / Tile); } }

        internal void ClearMaps()
        {
            heightMap = normalMap = slopeMap = colorMap = oceanMap = biomeMap = false;
            satelliteHeight = satelliteSlope = satelliteMap = satelliteBiome = false;
            vertexHeightMap16 = vertexHeightMap24 = false;
        }

        /// <summary> Switches off what this body can't have, such as terrain maps of a gas giant. </summary>
        internal void RemoveUnavailable()
        {
            if (!body.ocean)
            {
                oceanFloor = true;
                oceanMap = false;
            }

            if (body.pqsController == null)
            {
                heightMap = normalMap = slopeMap = colorMap = oceanMap = false;
                satelliteHeight = satelliteSlope = satelliteMap = satelliteBiome = false;
                vertexHeightMap16 = vertexHeightMap24 = false;
            }

            if (body.BiomeMap == null)
            {
                biomeMap = false;
                satelliteBiome = false;
            }
        }

        /// <summary>
        /// A map for VertexHeightMap16 or 24 is always one image of the whole body, with the real height of the terrain.
        /// If the other maps are different, it needs an export of its own.
        /// </summary>
        internal bool FitsVertexHeightMap
        {
            get { return Tile == Width && Width % 4 == 0 && !leaflet && !flipV && oceanFloor && LAToffset == 0 && (LONoffset == 0 || LONoffset == textureOffset); }
        }

        internal MapSettings ForVertexHeightMap()
        {
            MapSettings s = Clone();
            s.ClearMaps();
            s.vertexHeightMap16 = vertexHeightMap16;
            s.vertexHeightMap24 = vertexHeightMap24;
            s.width = s.tile = Mathf.Clamp(Width / 4 * 4, 4, 16384);
            s.level = null;
            s.leaflet = s.flipH = s.flipV = false;
            s.oceanFloor = true;
            s.LAToffset = s.LONoffset = 0;
            s.bitDepth = 8;
            s.printTile.Clear();
            s.printFrom = s.printTo = null;
            return s;
        }

        /// <summary> Maps with shaded relief are to look at, so they keep 0 degrees in the middle while the others match the textures of the game. </summary>
        internal bool CentersRelief
        {
            get { return AnySatellite && alignFlip && !leaflet && level == null && HasDefaultPosition(false); }
        }

        /// <summary> A single image can be shifted afterwards. Tiles can't, because they start at other longitudes. </summary>
        internal bool FitsRelief
        {
            get { return !CentersRelief || (Tile == Width && Width % 4 == 0); }
        }

        internal MapSettings ForRelief()
        {
            MapSettings s = Clone();
            s.ClearMaps();
            s.satelliteHeight = satelliteHeight;
            s.satelliteSlope = satelliteSlope;
            s.satelliteMap = satelliteMap;
            s.satelliteBiome = satelliteBiome;
            s.flipH = false;
            s.LONoffset = 0;
            return s;
        }

        internal MapSettings Clone()
        {
            MapSettings clone = (MapSettings)MemberwiseClone();
            clone.printTile = new List<int>(printTile);
            clone.altitudeColor = new List<KeyValuePair<double, Color>>(altitudeColor);
            return clone;
        }

        internal static MapSettings FromNode(ConfigNode node)
        {
            MapSettings s = new MapSettings();

            bool.TryParse(node.GetValue("heightMap"), out s.heightMap);
            bool.TryParse(node.GetValue("normalMap"), out s.normalMap);
            bool.TryParse(node.GetValue("slopeMap"), out s.slopeMap);
            if (!bool.TryParse(node.GetValue("colorMap"), out s.colorMap)) s.colorMap = true;
            bool.TryParse(node.GetValue("oceanMap"), out s.oceanMap);
            bool.TryParse(node.GetValue("biomeMap"), out s.biomeMap);
            bool.TryParse(node.GetValue("satelliteHeight"), out s.satelliteHeight);
            bool.TryParse(node.GetValue("satelliteSlope"), out s.satelliteSlope);
            bool.TryParse(node.GetValue("satelliteMap"), out s.satelliteMap);
            bool.TryParse(node.GetValue("satelliteBiome"), out s.satelliteBiome);
            bool.TryParse(node.GetValue("vertexHeightMap16"), out s.vertexHeightMap16);
            bool.TryParse(node.GetValue("vertexHeightMap24"), out s.vertexHeightMap24);

            s.body = Utility.FindBodyOrHome(node.GetValue("body"));

            if (!int.TryParse(node.GetValue("width"), out s.width) || s.width < 2) s.width = 2048;
            if (!int.TryParse(node.GetValue("tile"), out s.tile) || s.tile < 1) s.tile = 1024;
            if (int.TryParse(node.GetValue("level"), out int level)) s.level = Mathf.Clamp(level, 0, maxLevel);

            s.exportFolder = node.GetValue("exportFolder") ?? "";
            bool.TryParse(node.GetValue("leaflet"), out s.leaflet);
            if (s.level != null) s.leaflet = true;
            if (int.TryParse(node.GetValue("bitDepth"), out int depth) && depth > 8) s.bitDepth = 16;
            bool.TryParse(node.GetValue("flipV"), out s.flipV);
            s.SetDefaultPosition(s.leaflet);
            if (bool.TryParse(node.GetValue("flipH"), out bool flip)) s.flipH = flip;

            foreach (string text in node.GetValues("printTile"))
            {
                if (int.TryParse(text, out int i)) s.printTile.Add(i);
            }

            if (int.TryParse(node.GetValue("printFrom"), out int from)) s.printFrom = from;
            if (int.TryParse(node.GetValue("printTo"), out int to)) s.printTo = to;

            bool.TryParse(node.GetValue("alpha"), out s.alpha);
            if (!bool.TryParse(node.GetValue("oceanFloor"), out s.oceanFloor)) s.oceanFloor = true;
            TryParse.Color(node.GetValue("oceanColor"), out s.oceanColor);
            if (!TryParse.Double(node.GetValue("LAToffset"), out s.LAToffset)) s.LAToffset = 0;
            if (TryParse.Double(node.GetValue("LONoffset"), out double offset)) s.LONoffset = offset;
            s.altitudeColor = Utility.Parse(node.GetNode("AltitudeColor"), DefaultAltitudeColor());
            if (!TryParse.Float(node.GetValue("normalStrength"), out s.normalStrength)) s.normalStrength = 1;
            if (!TryParse.Color(node.GetValue("slopeMin"), out s.slopeMin)) s.slopeMin = DefaultSlopeMin;
            if (!TryParse.Color(node.GetValue("slopeMax"), out s.slopeMax)) s.slopeMax = DefaultSlopeMax;

            return s;
        }

        /// <summary> Writes only what differs from the defaults, so that the config stays readable. </summary>
        internal ConfigNode ToNode()
        {
            ConfigNode node = new ConfigNode("Maps");
            bool forLeaflet = leaflet || level != null;
            node.AddValue("body", body.name);

            Add(node, "heightMap", heightMap, false);
            Add(node, "normalMap", normalMap, false);
            Add(node, "slopeMap", slopeMap, false);
            Add(node, "colorMap", colorMap, true);
            Add(node, "oceanMap", oceanMap, false);
            Add(node, "biomeMap", biomeMap, false);
            Add(node, "satelliteHeight", satelliteHeight, false);
            Add(node, "satelliteSlope", satelliteSlope, false);
            Add(node, "satelliteMap", satelliteMap, false);
            Add(node, "satelliteBiome", satelliteBiome, false);
            Add(node, "vertexHeightMap16", vertexHeightMap16, false);
            Add(node, "vertexHeightMap24", vertexHeightMap24, false);

            if (level != null)
                node.AddValue("level", level.Value);
            else
                node.AddValue("width", width);

            node.AddValue("tile", tile);
            if (level == null) Add(node, "leaflet", leaflet, false);
            if (!string.IsNullOrEmpty(exportFolder)) node.AddValue("exportFolder", exportFolder);
            if (bitDepth != 8) node.AddValue("bitDepth", bitDepth);
            Add(node, "flipV", flipV, false);
            Add(node, "flipH", flipH, !forLeaflet);

            foreach (int i in printTile) node.AddValue("printTile", i);
            if (printFrom != null) node.AddValue("printFrom", printFrom.Value);
            if (printTo != null) node.AddValue("printTo", printTo.Value);

            Add(node, "oceanFloor", oceanFloor, true);
            Add(node, "alpha", alpha, false);
            if (oceanColor != null) node.AddValue("oceanColor", Utility.Print(oceanColor.Value));
            if (LAToffset != 0) node.AddValue("LAToffset", Utility.Print(LAToffset));
            if (LONoffset != (forLeaflet ? 0 : textureOffset)) node.AddValue("LONoffset", Utility.Print(LONoffset));
            if (normalStrength != 1) node.AddValue("normalStrength", Utility.Print(normalStrength));
            if (slopeMin != DefaultSlopeMin) node.AddValue("slopeMin", Utility.Print(slopeMin));
            if (slopeMax != DefaultSlopeMax) node.AddValue("slopeMax", Utility.Print(slopeMax));

            if (!altitudeColor.SequenceEqual(DefaultAltitudeColor()))
            {
                ConfigNode colors = node.AddNode("AltitudeColor");
                foreach (KeyValuePair<double, Color> pair in altitudeColor)
                    colors.AddValue(Utility.Print(pair.Key), Utility.Print(pair.Value));
            }

            return node;
        }

        internal static void Add(ConfigNode node, string name, bool value, bool defaultValue)
        {
            if (value != defaultValue) node.AddValue(name, value.ToString());
        }

        /// <summary> Which tiles to export: a selection, a range, or everything if neither is set. </summary>
        internal bool Print(int current)
        {
            bool from = (current >= printFrom) && !(current > printTo);
            bool to = (current <= printTo) && !(current < printFrom);

            return from || to || printTile.Contains(current) || (printTile.Count == 0 && printFrom == null && printTo == null);
        }

        internal string MapNames()
        {
            List<string> names = new List<string>();
            if (heightMap) names.Add("height");
            if (normalMap) names.Add("normal");
            if (slopeMap) names.Add("slope");
            if (colorMap) names.Add("colour");
            if (oceanMap) names.Add("ocean");
            if (biomeMap) names.Add("biome");
            if (satelliteMap) names.Add("satellite");
            if (satelliteHeight) names.Add("satellite height");
            if (satelliteSlope) names.Add("satellite slope");
            if (satelliteBiome) names.Add("satellite biome");
            if (vertexHeightMap16) names.Add("VertexHeightMap16");
            if (vertexHeightMap24) names.Add("VertexHeightMap24");
            return string.Join(", ", names.ToArray());
        }

        internal string Size()
        {
            if (level != null) return "zoom level " + level + (bitDepth == 16 ? ", 16 bit" : "");
            return Width + " x " + Width / 2 + (leaflet ? ", Leaflet tiles" : Tile < Width ? ", tiled" : "") + (bitDepth == 16 ? ", 16 bit" : "");
        }
    }
}
