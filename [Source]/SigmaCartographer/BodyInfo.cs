using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;


namespace SigmaCartographerPlugin
{
    /// <summary> Finds the highest and lowest points of a body, its average elevation and how much of it is under water. </summary>
    internal class BodyInfo : Job
    {
        const int candidates = 100;

        readonly double definition = 0.5;
        readonly List<string> names;

        internal BodyInfo(ConfigNode node) : this(node.GetValues("body"), TryParse.Double(node.GetValue("definition"), out double value) ? value : 0.5)
        {
        }

        /// <param name="bodies"> The internal names of the bodies, or nothing for all of them. </param>
        /// <param name="definition"> The distance between samples, in degrees. </param>
        internal BodyInfo(IEnumerable<string> bodies, double definition)
        {
            names = bodies.Distinct().ToList();
            this.definition = definition > 0 ? Math.Max(0.01, Math.Min(definition, 10)) : 0.5;
            title = (names.Count == 0 ? "All bodies" : string.Join(", ", names.ToArray())) + ": info (every " + Utility.Print(this.definition) + "°)";
        }

        internal override ConfigNode ToNode()
        {
            ConfigNode node = new ConfigNode("Info");
            foreach (string name in names) node.AddValue("body", name);
            node.AddValue("definition", Utility.Print(definition));
            return node;
        }

        internal override IEnumerator Run(JobRunner runner)
        {
            List<CelestialBody> bodies = new List<CelestialBody>();

            foreach (string name in names)
            {
                CelestialBody body = Utility.FindBody(name);
                if (body == null) Debug.LOG("BodyInfo", "WARNING - There is no body called '" + name + "'.");
                else bodies.Add(body);
            }

            if (names.Count == 0) bodies.AddRange(FlightGlobals.Bodies);
            bodies.RemoveAll(b => b.pqsController == null);
            if (bodies.Count == 0) throw new Exception("None of these bodies has a surface.");

            for (int i = 0; i < bodies.Count; i++)
            {
                folder = Utility.BodyFolder(bodies[i]);

                foreach (object step in Measure(runner, bodies[i], (double)i / bodies.Count, 1.0 / bodies.Count))
                    yield return step;
            }

            progress = 1;
        }

        IEnumerable Measure(JobRunner runner, CelestialBody body, double startProgress, double bodyProgress)
        {
            Best lowest = new Best(false);
            Best highest = new Best(true);

            double terrain = 0;
            double surface = 0;
            double underwater = 0;

            for (double LON = -180 + definition / 2; LON < 180; LON += definition)
            {
                for (double LAT = -90 + definition / 2; LAT < 90; LAT += definition)
                {
                    double ALT = body.TerrainAltitude(LAT, LON, true);

                    lowest.Add(LAT, LON, ALT);
                    highest.Add(LAT, LON, ALT);

                    if (ALT == 0) continue;

                    double area = Math.PI * (Math.Cos((LAT - definition / 2) / 180 * Math.PI) + Math.Cos((LAT + definition / 2) / 180 * Math.PI)) / (4 * 180 / definition * 360 / definition);

                    terrain += ALT * area;

                    if (ALT > 0)
                        surface += ALT * area;
                    else
                        underwater += area;

                    if (runner.OutOfTime)
                    {
                        progress = startProgress + bodyProgress * 0.8 * (LON + 180) / 360;
                        yield return null;
                    }
                }
            }

            // Look closer and closer around the best candidates
            for (double delta = definition; delta > 0.0001; delta /= 10)
            {
                Best next = new Best(false);
                foreach (object step in Refine(runner, body, lowest, next, delta)) yield return step;
                lowest = next;
            }

            progress = startProgress + bodyProgress * 0.9;

            for (double delta = definition; delta > 0.001; delta /= 10)
            {
                Best next = new Best(true);
                foreach (object step in Refine(runner, body, highest, next, delta)) yield return step;
                highest = next;
            }

            progress = startProgress + bodyProgress;

            List<string> text = new List<string>
            {
                "Lowest Point",
                "LAT = " + lowest.points[0].lat,
                "LON = " + lowest.points[0].lon,
                "ALT = " + lowest.points[0].alt,
                "",
                "Highest Point",
                "LAT = " + highest.points[0].lat,
                "LON = " + highest.points[0].lon,
                "ALT = " + highest.points[0].alt,
                "",
                "Average Elevation",
                "Terrain = " + terrain
            };

            if (body.ocean)
            {
                text.Add("Surface = " + surface);
                text.Add("");
                text.Add("Water Coverage = " + Math.Round(100 * underwater, 2) + "%");
            }

            Directory.CreateDirectory(folder);
            File.WriteAllLines(Utility.FreePath(folder + "Info.txt"), text.ToArray());
        }

        static IEnumerable Refine(JobRunner runner, CelestialBody body, Best from, Best to, double delta)
        {
            for (int i = 0; i < from.points.Count; i++)
            {
                LLA point = from.points[i];

                for (double LON = point.lon - delta / 2; LON <= point.lon + delta / 2; LON += delta / 10)
                {
                    for (double LAT = point.lat - delta / 2; LAT <= point.lat + delta / 2; LAT += delta / 10)
                        to.Add(LAT, LON, body.TerrainAltitude(LAT, LON, true));

                    if (runner.OutOfTime) yield return null;
                }
            }
        }

        /// <summary> Keeps the best points in order, without having to remember all others. </summary>
        sealed class Best
        {
            internal readonly List<LLA> points = new List<LLA>(candidates + 1);
            readonly bool highest;

            internal Best(bool highest)
            {
                this.highest = highest;
            }

            internal void Add(double lat, double lon, double alt)
            {
                int i = points.Count;
                if (i == candidates && !Beats(alt, points[i - 1].alt)) return;

                while (i > 0 && Beats(alt, points[i - 1].alt)) i--;

                points.Insert(i, new LLA(lat, lon, alt));
                if (points.Count > candidates) points.RemoveAt(candidates);
            }

            bool Beats(double a, double b)
            {
                return highest ? a > b : a < b;
            }
        }

        struct LLA
        {
            internal readonly double lat;
            internal readonly double lon;
            internal readonly double alt;

            internal LLA(double lat, double lon, double alt)
            {
                this.lat = lat;
                this.lon = lon;
                this.alt = alt;
            }
        }
    }
}
