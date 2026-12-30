using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    /// <summary> Everything one thread needs to sample a body on its own. </summary>
    internal sealed class SamplerSet
    {
        internal TerrainSampler terrain;
        internal CBAttributeMapSO biomes;
    }

    /// <summary>
    /// The mods of a PQS keep scratch values in their fields, so two threads can't share them.
    /// This makes a private copy of them for every thread, and shares only what is never written to.
    /// It only accepts parts of the stock game and a few of Kopernicus. Anything else could depend on things that aren't safe outside of the main thread.
    /// </summary>
    internal sealed class TerrainCloner
    {
        sealed class NotSupported : Exception
        {
            internal NotSupported(string reason) : base(reason) { }
        }

        /// <summary> A map that has to be copied into a MapSnapshot first. </summary>
        sealed class NeedsSnapshot : Exception
        {
            internal readonly MapSO map;

            internal NeedsSnapshot(MapSO map)
            {
                this.map = map;
            }
        }

        // Keeps the maps of a planet loaded, which is only possible on the main thread
        static readonly HashSet<string> ignoredMods = new HashSet<string> { "Kopernicus.OnDemand.PQSMod_OnDemandHandler" };

        // These only read their map
        static readonly HashSet<string> safeMods = new HashSet<string> { "KopernicusExpansion.VertexHeightMap32.PQSMod_VertexHeightMap16", "KopernicusExpansion.VertexHeightMap32.PQSMod_VertexHeightMap24" };

        // Never changes anything when it's used
        const string sharedBiomes = "Kopernicus.Components.KopernicusCBAttributeMapSO";

        sealed class ByReference : IEqualityComparer<object>
        {
            bool IEqualityComparer<object>.Equals(object a, object b) { return ReferenceEquals(a, b); }
            int IEqualityComparer<object>.GetHashCode(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
        }

        const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        // Bigger ones are the pixels of a map, which are only read
        const int maxArrayCopy = 16384;

        static readonly Assembly stock = typeof(PQS).Assembly;
        static readonly MethodInfo memberwiseClone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo modsField = typeof(PQS).GetField("mods", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo modCountField = typeof(PQS).GetField("modCount", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly Dictionary<Type, FieldInfo[]> fields = new Dictionary<Type, FieldInfo[]>();
        static readonly Dictionary<Type, bool> references = new Dictionary<Type, bool>();

        readonly Dictionary<object, object> copies = new Dictionary<object, object>(new ByReference());
        readonly Dictionary<MapSO, MapSnapshot> snapshots;

        TerrainCloner(Dictionary<MapSO, MapSnapshot> snapshots)
        {
            this.snapshots = snapshots;
        }

        /// <summary> Returns null, and says why, if this body has to stay on the main thread. </summary>
        /// <param name="original"> What the main thread uses. </param>
        /// <param name="snapshots"> Copies of the maps that can't be shared. </param>
        /// <param name="missing"> A map that has to be added to the snapshots before trying again. </param>
        internal static SamplerSet[] Create(int count, PQS pqs, SamplerSet original, Dictionary<MapSO, MapSnapshot> snapshots, out MapSO missing, out string reason)
        {
            missing = null;

            try
            {
                // Also makes sure that everything is loaded before it's copied
                Vector3d[] directions = Directions();
                double[] expected = Test(original, directions);

                SamplerSet[] sets = new SamplerSet[count];

                for (int i = 0; i < count; i++)
                {
                    TerrainCloner cloner = new TerrainCloner(snapshots);
                    sets[i] = new SamplerSet();
                    if (original.terrain != null) sets[i].terrain = new TerrainSampler(cloner.CopySphere(pqs));
                    if (original.biomes != null) sets[i].biomes = (CBAttributeMapSO)cloner.Copy(original.biomes);
                }

                Verify(sets, directions, expected);

                // Nobody else uses these spheres, so they can stay like this
                foreach (SamplerSet set in sets) set.terrain?.Open();

                reason = null;
                return sets;
            }
            catch (NeedsSnapshot e)
            {
                missing = e.map;
                reason = null;
                return null;
            }
            catch (Exception e)
            {
                reason = e is NotSupported ? e.Message : e.GetType().Name + ": " + e.Message;
                return null;
            }
        }

        /// <summary> How many pixels would have to be copied into snapshots. </summary>
        internal static long CountPixels(PQS pqs)
        {
            HashSet<MapSO> maps = new HashSet<MapSO>();

            foreach (PQSMod mod in (PQSMod[])modsField.GetValue(pqs))
            {
                if (!TakesPart(mod)) continue;

                foreach (FieldInfo field in GetFields(mod.GetType()))
                {
                    if (!typeof(MapSO).IsAssignableFrom(field.FieldType)) continue;

                    MapSO map = (MapSO)field.GetValue(mod);
                    if (map != null && !CanCopy(map)) maps.Add(map);
                }
            }

            return maps.Sum(m => (long)m.Width * m.Height);
        }

        #region Verification

        static Vector3d[] Directions()
        {
            System.Random random = new System.Random(1);
            Vector3d[] directions = new Vector3d[1000];

            for (int i = 0; i < directions.Length; i++)
                directions[i] = new Vector3d(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5).normalized;

            return directions;
        }

        static double[] Test(SamplerSet set, Vector3d[] directions)
        {
            double[] results = new double[directions.Length * 9];
            set.terrain?.Open();

            for (int i = 0; i < directions.Length; i++)
            {
                int n = i * 9;

                if (set.terrain != null)
                {
                    results[n] = set.terrain.Height(directions[i]);
                    Color color = set.terrain.Color(out double height);
                    results[n + 1] = height;
                    results[n + 2] = color.r;
                    results[n + 3] = color.g;
                    results[n + 4] = color.b;
                    results[n + 5] = color.a;
                }

                if (set.biomes != null)
                {
                    Color biome = set.biomes.GetAtt(Math.Asin(directions[i].y), Math.Atan2(directions[i].z, directions[i].x) + Math.PI).mapColor;
                    results[n + 6] = biome.r;
                    results[n + 7] = biome.g;
                    results[n + 8] = biome.b;
                }
            }

            set.terrain?.Close();
            return results;
        }

        /// <summary> All copies have to give the same results as the original, while they are running at the same time. </summary>
        static void Verify(SamplerSet[] sets, Vector3d[] directions, double[] expected)
        {
            string error = null;
            Thread[] threads = new Thread[sets.Length];

            for (int i = 0; i < sets.Length; i++)
            {
                SamplerSet set = sets[i];

                threads[i] = new Thread(() =>
                {
                    try
                    {
                        double[] results = Test(set, directions);
                        for (int k = 0; k < results.Length; k++)
                            if (!results[k].Equals(expected[k])) { error = "the copies don't give the same results"; break; }
                    }
                    catch (Exception e)
                    {
                        error = e.GetType().Name + ": " + e.Message;
                    }
                })
                { IsBackground = true };

                threads[i].Start();
            }

            foreach (Thread thread in threads) thread.Join();

            if (error != null) throw new NotSupported(error);
        }

        #endregion

        #region Copying

        static object ShallowCopy(object original)
        {
            return memberwiseClone.Invoke(original, null);
        }

        PQS CopySphere(PQS original)
        {
            // Mods from other assemblies are fine as long as they don't take part in this
            List<PQSMod> mods = new List<PQSMod>();

            foreach (PQSMod mod in (PQSMod[])modsField.GetValue(original))
            {
                if (!TakesPart(mod)) continue;
                if (mod.GetType().Assembly != stock && !safeMods.Contains(mod.GetType().FullName)) throw new NotSupported(mod.GetType().Name + " isn't part of the stock game");
                mods.Add(mod);
            }

            PQS sphere = (PQS)ShallowCopy(original);
            copies[original] = sphere;

            // All of them have to be known first, because they can refer to each other
            PQSMod[] result = new PQSMod[mods.Count];
            for (int i = 0; i < result.Length; i++)
                copies[mods[i]] = result[i] = (PQSMod)ShallowCopy(mods[i]);
            for (int i = 0; i < result.Length; i++)
                CopyFields(result[i]);

            modsField.SetValue(sphere, result);
            modCountField.SetValue(sphere, result.Length);
            return sphere;
        }

        /// <summary> Maps of the stock game keep their pixels in an array, which all copies can share. </summary>
        static bool CanCopy(MapSO map)
        {
            return map.GetType() == typeof(MapSO) || map.GetType() == typeof(CBAttributeMapSO);
        }

        static bool TakesPart(PQSMod mod)
        {
            Type type = mod.GetType();
            return (Overrides(type, "OnVertexBuildHeight") || Overrides(type, "OnVertexBuild")) && !ignoredMods.Contains(type.FullName);
        }

        static bool Overrides(Type type, string method)
        {
            MethodInfo info = type.GetMethod(method, BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(PQS.VertexBuildData) }, null);
            return info != null && info.DeclaringType != typeof(PQSMod);
        }

        object Copy(object original)
        {
            if (original == null) return null;
            if (copies.TryGetValue(original, out object known)) return known;

            Type type = original.GetType();

            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || original is Delegate || original is MemberInfo) return original;
            if (type.IsPointer) throw new NotSupported(type.Name + " can't be copied");

            if (original is AnimationCurve curve)
            {
                // Remembers the last key it used
                AnimationCurve copy = new AnimationCurve(curve.keys) { preWrapMode = curve.preWrapMode, postWrapMode = curve.postWrapMode };
                copies[original] = copy;
                return copy;
            }

            if (original is UnityEngine.Object)
            {
                if (!(original is MapSO)) return original;

                if (!CanCopy((MapSO)original))
                {
                    if (type.FullName == sharedBiomes) return original;
                    if (original is CBAttributeMapSO) throw new NotSupported(type.Name + " isn't part of the stock game");

                    MapSO map = (MapSO)original;
                    if (!snapshots.TryGetValue(map, out MapSnapshot snapshot)) throw new NeedsSnapshot(map);

                    object copy = ShallowCopy(snapshot);
                    copies[original] = copy;
                    CopyFields(copy);
                    return copy;
                }
            }
            else if (type.IsArray)
            {
                return CopyArray((Array)original, type.GetElementType());
            }
            else if (type.IsValueType)
            {
                // Already a copy of its own, because it's boxed
                if (HasReferences(type)) CopyFields(original);
                return original;
            }
            else if (type.Namespace != null && (type.Namespace.StartsWith("System") || type.Namespace.StartsWith("UnityEngine")))
            {
                if (!(original is IList)) return original;
            }
            else if (!type.Assembly.GetName().Name.StartsWith("Assembly-CSharp") && type.Assembly.GetName().Name != "Kopernicus")
            {
                throw new NotSupported(type.Name + " isn't part of the stock game");
            }
            else if (type.GetMethod("Finalize", BindingFlags.Instance | BindingFlags.NonPublic).DeclaringType != typeof(object))
            {
                throw new NotSupported(type.Name + " can't be copied");
            }

            object result = ShallowCopy(original);
            copies[original] = result;
            CopyFields(result);
            return result;
        }

        object CopyArray(Array original, Type element)
        {
            bool simple = element.IsPrimitive || element.IsEnum || element == typeof(string) || (element.IsValueType && !HasReferences(element));

            if (simple && original.Length > maxArrayCopy)
            {
                copies[original] = original;
                return original;
            }

            Array copy = (Array)original.Clone();
            copies[original] = copy;

            if (!simple)
            {
                if (original.Rank > 1) throw new NotSupported(element.Name + "[,] can't be copied");
                for (int i = 0; i < copy.Length; i++)
                    copy.SetValue(Copy(copy.GetValue(i)), i);
            }

            return copy;
        }

        void CopyFields(object target)
        {
            foreach (FieldInfo field in GetFields(target.GetType()))
            {
                object value = field.GetValue(target);
                object copy = Copy(value);
                if (!ReferenceEquals(value, copy) || field.FieldType.IsValueType) field.SetValue(target, copy);
            }
        }

        /// <summary> The fields that need more than a plain copy. </summary>
        static FieldInfo[] GetFields(Type type)
        {
            if (fields.TryGetValue(type, out FieldInfo[] known)) return known;

            List<FieldInfo> list = new List<FieldInfo>();

            // Unity takes care of its own
            for (Type t = type; t != null && t != typeof(object) && t.Namespace?.StartsWith("UnityEngine") != true; t = t.BaseType)
            {
                FieldInfo[] own = t.GetFields(declared);
                if (own.Any(f => f.FieldType.IsPointer || f.FieldType == typeof(IntPtr) || f.FieldType == typeof(UIntPtr))) throw new NotSupported(type.Name + " can't be copied");
                list.AddRange(own.Where(f => !f.FieldType.IsPrimitive && !f.FieldType.IsEnum && f.FieldType != typeof(string) && (!f.FieldType.IsValueType || HasReferences(f.FieldType))));
            }

            return fields[type] = list.ToArray();
        }

        static bool HasReferences(Type type)
        {
            if (references.TryGetValue(type, out bool known)) return known;

            bool result = false;
            foreach (FieldInfo field in type.GetFields(declared))
            {
                Type t = field.FieldType;
                if (t == type || t.IsPrimitive && t != typeof(IntPtr) && t != typeof(UIntPtr) || t.IsEnum) continue;
                if (t.IsPointer || t == typeof(IntPtr) || t == typeof(UIntPtr)) throw new NotSupported(type.Name + " can't be copied");
                if (!t.IsValueType || HasReferences(t)) { result = true; break; }
            }

            return references[type] = result;
        }

        #endregion
    }
}
