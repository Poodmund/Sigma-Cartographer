using System.Linq;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    /// <summary> Everything a 'Render' node can hold. </summary>
    internal class RenderSettings
    {
        /// <summary> Maps that can be drawn on the planet: the name in the config, and the folder it is exported to. </summary>
        internal static readonly string[] maps = { "colorMap", "satelliteMap", "heightMap", "satelliteHeight", "slopeMap", "satelliteSlope", "normalMap", "oceanMap", "biomeMap", "satelliteBiome" };
        /// <summary> Textures the game already uses. </summary>
        internal static readonly string[] stock = { "INTERNAL/satelliteMap", "INTERNAL/colorMap", "INTERNAL/satelliteBiome", "INTERNAL/biomeMap" };

        internal CelestialBody body;
        internal string texture = "";
        internal int size = 2048;
        internal string name = "";
        internal string exportFolder = "";
        internal double LAToffset = 0;
        internal double LONoffset = 0;
        internal double lightLAT = 0;
        internal double lightLON = 0;
        internal Color background = Color.clear;
        internal bool unlit = false;
        internal Color? color = null;
        internal Color? specColor = null;
        internal float? shininess = null;

        /// <summary> How to draw the map, for textures that have to be generated first. </summary>
        internal MapSettings map = new MapSettings();
        internal int? mapWidth = null;

        internal bool NeedsMap
        {
            get { return maps.Contains(texture); }
        }

        internal static RenderSettings FromNode(ConfigNode node)
        {
            RenderSettings s = new RenderSettings();

            s.body = Utility.FindBodyOrHome(node.GetValue("body"));
            s.texture = node.GetValue("texture") ?? "";
            if (!int.TryParse(node.GetValue("size"), out s.size) || s.size < 1) s.size = 2048;
            s.name = node.GetValue("name") ?? "";
            s.exportFolder = node.GetValue("exportFolder") ?? "";
            if (!TryParse.Double(node.GetValue("LAToffset"), out s.LAToffset)) s.LAToffset = 0;
            if (!TryParse.Double(node.GetValue("LONoffset"), out s.LONoffset)) s.LONoffset = 0;
            if (!TryParse.Double(node.GetValue("lightLAT"), out s.lightLAT)) s.lightLAT = 0;
            if (!TryParse.Double(node.GetValue("lightLON"), out s.lightLON)) s.lightLON = 0;
            if (!TryParse.Color(node.GetValue("backgroundColor"), out s.background)) s.background = Color.clear;
            bool.TryParse(node.GetValue("unlit"), out s.unlit);
            TryParse.Color(node.GetValue("_Color"), out s.color);
            TryParse.Color(node.GetValue("_SpecColor"), out s.specColor);
            if (TryParse.Float(node.GetValue("_Shininess"), out float shininess)) s.shininess = shininess;

            s.map = MapSettings.FromNode(node);
            if (int.TryParse(node.GetValue("width"), out int width) && width > 1) s.mapWidth = width;

            return s;
        }

        internal ConfigNode ToNode()
        {
            // Start from the map, for the settings that both have in common
            MapSettings look = map.Clone();
            look.body = body;
            look.ClearMaps();
            look.colorMap = true;
            look.level = null;
            look.bitDepth = 8;
            look.leaflet = look.flipV = false;
            look.LAToffset = 0;
            look.SetDefaultPosition(false);
            look.exportFolder = exportFolder;
            look.printTile.Clear();
            look.printFrom = look.printTo = null;

            ConfigNode node = look.ToNode();
            node.name = "Render";
            node.RemoveValues("width");
            node.RemoveValues("tile");

            node.AddValue("texture", texture);
            node.AddValue("size", size);
            if (mapWidth != null) node.AddValue("width", mapWidth.Value);
            if (!string.IsNullOrEmpty(name)) node.AddValue("name", name);
            if (LAToffset != 0) node.AddValue("LAToffset", Utility.Print(LAToffset));
            if (LONoffset != 0) node.AddValue("LONoffset", Utility.Print(LONoffset));
            if (lightLAT != 0) node.AddValue("lightLAT", Utility.Print(lightLAT));
            if (lightLON != 0) node.AddValue("lightLON", Utility.Print(lightLON));
            if (background != Color.clear) node.AddValue("backgroundColor", Utility.Print(background));
            MapSettings.Add(node, "unlit", unlit, false);
            if (color != null) node.AddValue("_Color", Utility.Print(color.Value));
            if (specColor != null) node.AddValue("_SpecColor", Utility.Print(specColor.Value));
            if (shininess != null) node.AddValue("_Shininess", Utility.Print(shininess.Value));

            return node;
        }

        /// <summary> The maps this render needs: the texture, and a normal map if it's shaded. </summary>
        internal MapSettings ToMapSettings()
        {
            MapSettings s = map.Clone();
            s.body = body;
            s.ClearMaps();

            switch (texture)
            {
                case "heightMap": s.heightMap = true; break;
                case "satelliteHeight": s.heightMap = s.normalMap = true; break;
                case "normalMap": s.normalMap = true; break;
                case "slopeMap": s.slopeMap = true; break;
                case "satelliteSlope": s.slopeMap = s.normalMap = true; break;
                case "colorMap": s.colorMap = true; break;
                case "satelliteMap": s.colorMap = s.normalMap = true; break;
                case "oceanMap": s.oceanMap = true; break;
                case "biomeMap": s.biomeMap = true; break;
                case "satelliteBiome": s.biomeMap = s.normalMap = true; break;
            }

            // Matches the way the texture wraps around the mesh of the planet
            s.width = s.tile = mapWidth ?? size;
            s.level = null;
            s.leaflet = false;
            s.bitDepth = 8;
            s.flipV = false;
            s.flipH = true;
            s.alignFlip = false;
            s.LAToffset = 0;
            s.LONoffset = -90;
            s.exportFolder = exportFolder;
            s.printTile.Clear();
            s.printFrom = s.printTo = null;

            return s;
        }
    }
}
