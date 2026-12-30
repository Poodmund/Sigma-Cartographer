using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;


namespace SigmaCartographerPlugin
{
    /// <summary> Takes a picture of a body as seen from space. </summary>
    internal class PlanetRenderer : Job
    {
        readonly RenderSettings s;

        MapGenerator generator;
        GameObject sphere;
        Material material;
        Texture2D mainTex;
        Texture2D bumpMap;
        Texture2D image;

        internal PlanetRenderer(RenderSettings settings)
        {
            s = settings;
            title = Utility.DisplayName(s.body) + ": render of " + (string.IsNullOrEmpty(s.texture) ? "nothing" : s.texture) + " (" + s.size + " x " + s.size + ")";
        }

        internal override ConfigNode ToNode()
        {
            return s.ToNode();
        }

        internal override IEnumerator Run(JobRunner runner)
        {
            if (string.IsNullOrEmpty(s.texture)) throw new Exception("The render doesn't say which texture to use.");
            if (s.body.scaledBody == null) throw new Exception(s.body.name + " can't be seen from space.");
            if (s.size > SystemInfo.maxTextureSize) throw new Exception("This graphics card can't draw more than " + SystemInfo.maxTextureSize + " pixels.");

            string subfolder = "Render/" + (!string.IsNullOrEmpty(s.name) ? s.name + "/" : "");
            TryParse.Path(s.exportFolder, s.body, out string path);
            folder = path + subfolder;

            if (s.NeedsMap)
            {
                MapSettings settings = s.ToMapSettings();
                if (settings.Tile > SystemInfo.maxTextureSize) throw new Exception("This graphics card can't use maps wider than " + SystemInfo.maxTextureSize + " pixels.");

                generator = new MapGenerator(settings, subfolder, true);
                IEnumerator steps = generator.Run(runner);

                while (steps.MoveNext())
                {
                    progress = generator.progress * 0.95;
                    yield return steps.Current;
                }

                mainTex = generator.GetTexture(s.texture == "heightMap" || s.texture == "satelliteHeight" ? "HeightMap/"
                                             : s.texture == "slopeMap" || s.texture == "satelliteSlope" ? "SlopeMap/"
                                             : s.texture == "colorMap" || s.texture == "satelliteMap" ? "ColorMap/"
                                             : s.texture == "biomeMap" || s.texture == "satelliteBiome" ? "BiomeMap/"
                                             : s.texture == "oceanMap" ? "OceanMap/" : "NormalMap/");

                if (s.texture.StartsWith("satellite")) bumpMap = generator.GetTexture("NormalMap/");
                if (mainTex == null) throw new Exception(s.body.name + " doesn't have a " + s.texture + ".");
            }
            else
            {
                // Kopernicus unloads the textures of planets that aren't on screen
                foreach (object step in LoadScaledTextures()) yield return step;
            }

            // Work on a copy of the material, so that the planet in the game keeps its looks
            material = new Material(s.body.scaledBody.GetComponent<MeshRenderer>().sharedMaterial);

            if (material.shader.name.StartsWith("Terrain/"))
            {
                Shader simple = Shader.Find("Terrain/Scaled Planet (Simple)");
                if (simple != null) material.shader = simple;
            }

            if (s.color != null) material.SetColor("_Color", s.color.Value);
            if (s.specColor != null) material.SetColor("_SpecColor", s.specColor.Value);
            if (s.shininess != null) material.SetFloat("_Shininess", s.shininess.Value);

            SetTextures();

            if (s.unlit && material.HasProperty("_ResourceMap"))
            {
                material.SetTexture("_ResourceMap", material.GetTexture("_MainTex"));
                material.SetTexture("_MainTex", Utility.black);
            }

            sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.DestroyImmediate(sphere.GetComponent<Collider>());
            sphere.GetComponent<MeshFilter>().sharedMesh = s.body.scaledBody.GetComponent<MeshFilter>().sharedMesh;
            sphere.GetComponent<MeshRenderer>().sharedMaterial = material;

            PreviewGenerator.BackgroundColor = s.background;
            PreviewGenerator.LAToffset = s.LAToffset;
            PreviewGenerator.LONoffset = s.LONoffset;

            image = PreviewGenerator.GenerateModelPreview(sphere.transform, s.size, s.size, s.lightLAT, s.lightLON);
            if (image == null) throw new Exception("Couldn't draw " + s.body.name + ".");

            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Utility.FreePath(folder + "Image.png"), image.EncodeToPNG());
            progress = 1;
        }

        void SetTextures()
        {
            if (s.NeedsMap)
            {
                material.SetTexture("_MainTex", mainTex);
                material.SetTexture("_BumpMap", bumpMap != null ? bumpMap : Utility.flat);
            }
            else if (s.texture.StartsWith("FILEPATH/"))
            {
                string file = s.texture.Substring(9);
                Texture texture = Resources.FindObjectsOfTypeAll<Texture>().FirstOrDefault(t => t.name == file);
                if (texture == null) throw new Exception("There is no texture called '" + file + "'.");
                material.SetTexture("_MainTex", texture);
            }
            else if (s.texture == "INTERNAL/colorMap")
            {
                material.SetTexture("_BumpMap", Utility.flat);
            }
            else if (s.texture == "INTERNAL/biomeMap" || s.texture == "INTERNAL/satelliteBiome")
            {
                if (s.body.BiomeMap == null) throw new Exception(s.body.name + " doesn't have any biomes.");
                if (s.texture == "INTERNAL/biomeMap") material.SetTexture("_BumpMap", Utility.flat);
                mainTex = s.body.BiomeMap.CompileToTexture();
                material.SetTexture("_MainTex", mainTex);
            }
            else if (s.texture != "INTERNAL/satelliteMap")
            {
                throw new Exception("'" + s.texture + "' isn't a texture that can be rendered.");
            }
        }

        IEnumerable LoadScaledTextures()
        {
            // Not a reference to Kopernicus, because the mod has to work without it
            Component onDemand = s.body.scaledBody.GetComponents<MonoBehaviour>().FirstOrDefault(c => c != null && c.GetType().Name == "ScaledSpaceOnDemand");
            if (onDemand == null) yield break;

            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo load = onDemand.GetType().GetMethod("LoadTextures", any, null, Type.EmptyTypes, null);
            FieldInfo isLoaded = onDemand.GetType().GetField("isLoaded", any);

            if (load == null)
            {
                Debug.LOG("PlanetRenderer", "WARNING - Kopernicus may not have loaded the textures of " + s.body.name + ".");
                yield break;
            }

            if (isLoaded != null && isLoaded.FieldType == typeof(bool) && (bool)isLoaded.GetValue(onDemand)) yield break;

            load.Invoke(onDemand, null);

            // Newer versions load them in the background
            for (int i = 0; i < 300; i++)
            {
                yield return null;
                if (i > 2 && s.body.scaledBody.GetComponent<MeshRenderer>().sharedMaterial.GetTexture("_MainTex") != null) yield break;
            }
        }

        internal override void CleanUp()
        {
            generator?.CleanUp();

            if (sphere != null) Object.DestroyImmediate(sphere);
            if (material != null) Object.DestroyImmediate(material);
            if (mainTex != null) Object.DestroyImmediate(mainTex);
            if (bumpMap != null) Object.DestroyImmediate(bumpMap);
            if (image != null) Object.DestroyImmediate(image);
        }
    }
}
