using System;
using System.Reflection;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    /// <summary>
    /// Asks the terrain system of a body for heights and colors, without building any terrain.
    /// The mods of a PQS keep scratch values in their fields, so this has to stay on the main thread.
    /// </summary>
    internal sealed class TerrainSampler
    {
        static readonly MethodInfo buildHeight = typeof(PQS).GetMethod("Mod_OnVertexBuildHeight", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly MethodInfo build = typeof(PQS).GetMethod("Mod_OnVertexBuild", BindingFlags.Instance | BindingFlags.NonPublic);

        readonly PQS pqs;
        readonly Action<PQS.VertexBuildData, bool> modOnVertexBuildHeight;
        readonly Action<PQS.VertexBuildData> modOnVertexBuild;
        readonly PQS.VertexBuildData data = new PQS.VertexBuildData();

        bool open = false;
        bool wasBuildingMaps;
        bool wasFakeBuild;

        internal readonly double radius;
        internal readonly double radiusMin;
        internal readonly double radiusDelta;

        internal TerrainSampler(PQS pqs)
        {
            this.pqs = pqs;

            // A sphere that never started has no list of mods yet, and would come out as a perfect ball
            if (!pqs.isStarted && pqs.radiusDelta == 0)
            {
                pqs.SetupExternalRender();
                pqs.CloseExternalRender();
                pqs.isFakeBuild = false;
            }

            modOnVertexBuildHeight = (Action<PQS.VertexBuildData, bool>)Delegate.CreateDelegate(typeof(Action<PQS.VertexBuildData, bool>), pqs, buildHeight);
            modOnVertexBuild = (Action<PQS.VertexBuildData>)Delegate.CreateDelegate(typeof(Action<PQS.VertexBuildData>), pqs, build);

            radius = pqs.radius;
            radiusMin = pqs.radiusMin;
            radiusDelta = pqs.radiusDelta;
        }

        /// <summary> Call before a batch of samples. The game may be using the same sphere, so never leave it open between frames. </summary>
        internal void Open()
        {
            if (open) return;

            wasBuildingMaps = pqs.isBuildingMaps;
            wasFakeBuild = pqs.isFakeBuild;
            pqs.isBuildingMaps = true;
            pqs.isFakeBuild = true;
            open = true;
        }

        internal void Close()
        {
            if (!open) return;

            pqs.isBuildingMaps = wasBuildingMaps;
            pqs.isFakeBuild = wasFakeBuild;
            open = false;
        }

        /// <summary> Returns the distance of the surface from the center of the body. </summary>
        internal double Height(Vector3d direction)
        {
            Reset();
            data.directionFromCenter = direction;
            data.vertHeight = radius;
            modOnVertexBuildHeight(data, true);
            return data.vertHeight;
        }

        /// <summary> Returns the color of the point given to the last call of Height(). Some mods also move the surface here. </summary>
        internal Color Color(out double height)
        {
            modOnVertexBuild(data);
            height = data.vertHeight;
            return data.vertColor;
        }

        // Reusing one object saves a lot of garbage, but the mods have to see it as if it was new
        void Reset()
        {
            data.buildQuad = null;
            data.globalV = Vector3d.zero;
            data.directionD = Vector3d.zero;
            data.directionXZ = Vector3d.zero;
            data.vertIndex = 0;
            data.vertColor = new Color(0, 0, 0, 0);
            data.u = data.v = 0;
            data.u2 = data.v2 = 0;
            data.u3 = data.v3 = 0;
            data.u4 = data.v4 = 0;
            data.gnomonicU = data.gnomonicV = 0;
            data.allowScatter = false;
            data.gnomonicPlane = 0;
            data.latitude = data.longitude = 0;
        }
    }
}
