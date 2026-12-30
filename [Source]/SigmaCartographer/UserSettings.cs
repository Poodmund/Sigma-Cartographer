using System;
using System.IO;
using System.Linq;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    internal class UserSettings : MonoBehaviour
    {
        internal const string nodeName = "SigmaCartographer";
        const string folder = "GameData/Sigma/Cartographer/";
        const string file = "Settings";

        internal static readonly string[] jobNodes = { "Maps", "Render", "Info" };

        /// <summary> Absolute path of the mod folder. </summary>
        internal static string Folder
        {
            get { return KSPUtil.ApplicationRootPath + folder; }
        }

        static string FilePath
        {
            get { return Folder + file + ".cfg"; }
        }

        /// <summary> The settings as they were when the game loaded, including any ModuleManager patches. </summary>
        internal static ConfigNode Loaded
        {
            get
            {
                return GameDatabase.Instance?.GetConfigs(nodeName)?.FirstOrDefault(n => n.url == (folder.Substring(9) + file + "/" + nodeName))?.config;
            }
        }

        /// <summary> The settings as they are on disk right now. </summary>
        internal static ConfigNode Read()
        {
            ConfigNode root = File.Exists(FilePath) ? ConfigNode.Load(FilePath) : null;
            return root?.GetNode(nodeName) ?? new ConfigNode(nodeName);
        }

        /// <summary> Changes the settings on disk, and keeps everything else that is in the file. </summary>
        internal static void Change(Action<ConfigNode> change)
        {
            ConfigNode root = (File.Exists(FilePath) ? ConfigNode.Load(FilePath) : null) ?? new ConfigNode();
            ConfigNode node = root.GetNode(nodeName) ?? root.AddNode(nodeName);

            change(node);

            Directory.CreateDirectory(Folder);
            root.Save(FilePath);
        }

        static bool? autoRun;
        internal static bool AutoRun
        {
            get
            {
                if (autoRun == null)
                    autoRun = bool.TryParse(Loaded?.GetValue("autoRun"), out bool value) && value;
                return autoRun.Value;
            }
            set
            {
                autoRun = value;
                Change(n => n.SetValue("autoRun", value.ToString(), true));
            }
        }

        static bool? useCores;
        /// <summary> Whether exports may use more than one processor core. </summary>
        internal static bool UseCores
        {
            get
            {
                if (useCores == null)
                    useCores = !bool.TryParse(Loaded?.GetValue("useCores"), out bool value) || value;
                return useCores.Value;
            }
            set
            {
                useCores = value;
                Change(n => n.SetValue("useCores", value.ToString(), true));
            }
        }

        static int? frameTime;
        /// <summary> How many milliseconds of each frame an export may use. </summary>
        internal static int FrameTime
        {
            get
            {
                if (frameTime == null)
                    frameTime = int.TryParse(Loaded?.GetValue("frameTime"), out int value) && value > 0 ? Math.Min(value, 2000) : 50;
                return frameTime.Value;
            }
            set
            {
                frameTime = value;
                Change(n => n.SetValue("frameTime", value.ToString(), true));
            }
        }

        void Awake()
        {
            if (!Directory.Exists(Folder))
            {
                UnityEngine.Debug.Log(Debug.Tag + " WARNING: Missing folder => " + folder);
                return;
            }

            if (ConfigNode.Load(FilePath)?.HasNode(nodeName) != true)
                Change(n => n.AddValue("autoRun", "False"));
        }
    }
}
