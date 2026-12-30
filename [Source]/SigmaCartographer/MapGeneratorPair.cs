using System.Collections;
using System.Collections.Generic;
using System.Linq;


namespace SigmaCartographerPlugin
{
    /// <summary> Exports maps one after the other that can't be made at the same time, such as tiles with and without shaded relief. </summary>
    internal class MapGeneratorPair : Job
    {
        readonly MapSettings original;
        readonly MapGenerator[] parts;

        internal MapGeneratorPair(MapSettings settings, List<MapSettings> split)
        {
            original = settings;

            parts = split.Select(part => new MapGenerator(part)).ToArray();
            title = parts[0].title + " and " + string.Join(", ", split.Skip(1).Select(part => part.MapNames()).ToArray());
        }

        internal override ConfigNode ToNode()
        {
            return original.ToNode();
        }

        internal override IEnumerator Run(JobRunner runner)
        {
            for (int i = 0; i < parts.Length; i++)
            {
                IEnumerator steps = parts[i].Run(runner);

                while (steps.MoveNext())
                {
                    progress = (i + parts[i].progress) / parts.Length;
                    yield return steps.Current;
                }

                folder = parts[i].folder;
                warning = parts[i].warning ?? warning;
                parts[i].CleanUp();
            }

            progress = 1;
        }

        internal override void CleanUp()
        {
            foreach (MapGenerator part in parts) part.CleanUp();
        }
    }
}
