using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    internal static class Utility
    {
        internal static List<KeyValuePair<double, Color>> Parse(ConfigNode node, List<KeyValuePair<double, Color>> defaultValue)
        {
            if (node == null || node.values.Count == 0) return defaultValue;

            List<KeyValuePair<double, Color>> list = new List<KeyValuePair<double, Color>>();

            for (int i = 0; i < node.values.Count; i++)
            {
                ConfigNode.Value val = node.values[i];

                if (!TryParse.Double(val.name, out double alt) || !TryParse.Color(val.value, out Color color))
                    return defaultValue;

                list.Add(new KeyValuePair<double, Color>(alt, color));
            }

            return list.OrderBy(v => v.Key).ToList();
        }

        internal static string Print(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        internal static string Print(float value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        internal static string Print(Color color)
        {
            string text = Print(color.r) + "," + Print(color.g) + "," + Print(color.b);
            return color.a == 1 ? text : text + "," + Print(color.a);
        }

        /// <summary> Short enough for a text field, and still more precise than the 256 steps of an image. </summary>
        internal static string PrintShort(Color color)
        {
            Func<float, string> print = v => v.ToString("0.####", CultureInfo.InvariantCulture);
            string text = print(color.r) + ", " + print(color.g) + ", " + print(color.b);
            return color.a == 1 ? text : text + ", " + print(color.a);
        }

        /// <summary> Finds a body by its internal name. Kopernicus packs don't always use the same one for both. </summary>
        internal static CelestialBody FindBody(string name)
        {
            return FlightGlobals.Bodies.FirstOrDefault(b => b.name == name) ?? FlightGlobals.Bodies.FirstOrDefault(b => b.transform.name == name);
        }

        internal static CelestialBody FindBodyOrHome(string name)
        {
            CelestialBody body = FindBody(name);

            if (body == null)
            {
                body = FlightGlobals.GetHomeBody();
                if (!string.IsNullOrEmpty(name)) Debug.LOG("FindBody", "WARNING - There is no body called '" + name + "', using " + body.name + " instead.");
            }

            return body;
        }

        /// <summary> The name players see, without the gender tag KSP keeps at the end. </summary>
        internal static string DisplayName(CelestialBody body)
        {
            string text = string.IsNullOrEmpty(body.bodyDisplayName) ? body.name : body.bodyDisplayName;
            int tag = text.IndexOf('^');
            if (tag > 0) text = text.Substring(0, tag);

            // 'The Mun' reads better as 'Mun' in a list
            return text == "The " + body.name ? body.name : text;
        }

        internal static string BodyFolder(CelestialBody body)
        {
            return UserSettings.Folder + "PluginData/" + body.transform.name + "/";
        }

        /// <summary> What to add to a name that is already taken. The line keeps 'Tile0001' and 'Tile0000_01' apart. </summary>
        internal static string Number(int n)
        {
            return n == 0 ? "" : "_" + n.ToString("D2");
        }

        /// <summary> Exports never replace a file. If there is one already, this returns the next free name. </summary>
        internal static string FreePath(string path)
        {
            string start = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path));
            string extension = Path.GetExtension(path);
            int n = 0;

            while (File.Exists(start + Number(n) + extension)) n++;

            return start + Number(n) + extension;
        }

        static Texture2D _flat;
        /// <summary>
        /// A normal map without any relief, in the format of the planet shaders.
        /// Without a texture, Unity uses its own flat one. That has a different format, which makes the light come from the side.
        /// </summary>
        internal static Texture2D flat
        {
            get
            {
                if (!_flat)
                {
                    _flat = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    _flat.SetPixel(0, 0, new Color(0.5f, 0.5f, 0.5f, 0.5f));
                    _flat.Apply();
                }

                return _flat;
            }
        }

        static Texture2D _black;
        internal static Texture2D black
        {
            get
            {
                if (!_black)
                {
                    _black = new Texture2D(1, 1);
                    _black.SetPixel(0, 0, new Color(0, 0, 0, 1));
                    _black.Apply();
                }

                return _black;
            }
        }
    }

    internal static class TryParse
    {
        internal static bool Double(string s, out double value)
        {
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        internal static bool Float(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal static bool Color(string s, out Color? color)
        {
            bool valid = Color(s, out Color c);
            color = valid ? c : (Color?)null;
            return valid;
        }

        internal static bool Color(string s, out Color color)
        {
            float r = 0;
            float g = 0;
            float b = 0;
            float a = 1;

            string[] array = s?.Split(',');

            bool valid = array?.Length > 2 && Float(array[0], out r) && Float(array[1], out g) && Float(array[2], out b);

            if (valid && array.Length > 3)
                valid = Float(array[3], out a);

            color = valid ? new Color(r, g, b, a) : new Color(1, 1, 1, 1);

            return valid;
        }

        /// <summary> Resolves an export folder. It always stays inside the folder of the body. </summary>
        internal static bool Path(string s, CelestialBody body, out string path)
        {
            path = Utility.BodyFolder(body);

            if (string.IsNullOrEmpty(s)) return false;

            try
            {
                if (!s.EndsWith("/")) s += "/";

                string root = System.IO.Path.GetFullPath(path);

                if (System.IO.Path.GetFullPath(System.IO.Path.Combine(root, s)).StartsWith(root))
                {
                    path += s;
                    return true;
                }
            }
            catch (Exception)
            {
            }

            Debug.LOG("TryParse.Path", "ERROR - Specified path is not valid. (" + s + ")");
            return false;
        }
    }
}
