using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Splines;
using UnityEngine.UI;
using Object = UnityEngine.Object;

/// Tools > BusJam > Generate All Game Assets & Scene builds every material, mesh, prefab, UI sprite,
/// level and the playable MainGame scene from code. Running it again regenerates everything in place.
public static class GameAssetGenerator
{
    public const string ScenePath = "Assets/Scenes/MainGame.unity";
    const string MatDir = "Assets/Materials", PrefabDir = "Assets/Prefabs", MeshDir = "Assets/Prefabs/Meshes",
        SpriteDir = "Assets/Sprites", LevelDir = "Assets/Resources/Levels", SettingsDir = "Assets/Settings";
    const int BakedLevelCount = 30;
    const string FontPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";
    const int VehicleLayer = 8, SlotLayer = 9;

    static readonly Color Navy = Hex("#1E2433");
    static readonly Color Ambient = Hex("#B8C6E0"), SunColor = Hex("#FFFDF8");
    const float SunIntensity = 1.25f;
    static readonly Vector3 SunEuler = new Vector3(55f, -35f, 0f);

    static Color Hex(string h) => ColorPalette.Hex(h);

    [MenuItem("Tools/BusJam/Generate All Game Assets & Scene")]
    public static void GenerateAll()
    {
        if (!EnsureTmpEssentials()) return;
        foreach (var dir in new[] { MatDir, PrefabDir, MeshDir, SpriteDir, LevelDir, SettingsDir, "Assets/Scenes" })
            Directory.CreateDirectory(dir);
        AssetDatabase.Refresh();

        EnsureLayers();
        SetupRenderPipeline();
        ConfigurePlayer();

        var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath);
        var outlineFont = OutlineFontMaterial(font);
        var mats = new Mats();
        var sprites = CreateSprites();

        var stickman = BuildStickman(mats);
        var wheel = BuildWheelMesh();
        var car = BuildVehicle(VehicleType.Car, mats, wheel, sprites, font, outlineFont);
        var van = BuildVehicle(VehicleType.Van, mats, wheel, sprites, font, outlineFont);
        var bus = BuildVehicle(VehicleType.Bus, mats, wheel, sprites, font, outlineFont);
        var confetti = BuildConfetti(mats);
        var impact = BuildImpact(mats);
        var dust = BuildDust(mats);
        var arena = BuildArena(mats, font);
        BakeLevels();

        BuildScene(arena, stickman, car, van, bus, confetti, impact, dust, sprites, font, outlineFont);
        ValidateWiring("Environment_Arena", "Stickman_Prefab", "Car_Prefab", "Van_Prefab", "Bus_Prefab");
        AssetDatabase.SaveAssets();
        Debug.Log($"[BusJam] Generated assets, {BakedLevelCount} verified levels and {ScenePath}");
    }

    /// Batch entry: Unity -batchmode -executeMethod GameAssetGenerator.BatchGenerate -quit
    public static void BatchGenerate() => GenerateAll();

    /// Levels are baked as part of the full build, so this is the same pass under the name designers look for.
    [MenuItem("Tools/BusJam/Bake 30 Verified Solvable Levels & Rebuild Scene")]
    public static void BakeLevelsAndRebuildScene() => GenerateAll();

    [MenuItem("Tools/BusJam/Build Android APK")]
    public static void BuildAndroid()
    {
        Directory.CreateDirectory("Builds");
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = "Builds/RoadwaysBusGame.apk",
            target = BuildTarget.Android,
        });
        Debug.Log($"[BusJam] Android build: {report.summary.result}, {report.summary.totalSize / (1024 * 1024)} MB");
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded && Application.isBatchMode)
            EditorApplication.Exit(1);
    }

    // ------------------------------------------------------------------ project setup

    static bool EnsureTmpEssentials()
    {
        if (AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath) != null) return true;
        AssetDatabase.importPackageCompleted += OnTmpImported;
        UnityEditor.AssetPackage.Package.Import("Packages/com.unity.ugui/Package Resources/TMP Essential Resources.unitypackage", false);
        Debug.Log("[BusJam] Importing TMP Essential Resources; generation continues when that finishes.");
        return false;
    }

    static void OnTmpImported(string package)
    {
        AssetDatabase.importPackageCompleted -= OnTmpImported;
        EditorApplication.delayCall += GenerateAll;
    }

    static void EnsureLayers()
    {
        var tagManager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
        var layers = tagManager.FindProperty("layers");
        layers.GetArrayElementAtIndex(VehicleLayer).stringValue = "Vehicle";
        layers.GetArrayElementAtIndex(SlotLayer).stringValue = "Slot";
        tagManager.ApplyModifiedPropertiesWithoutUndo();
    }

    static void SetupRenderPipeline()
    {
        const string assetPath = SettingsDir + "/URP_Asset.asset", rendererPath = SettingsDir + "/URP_Renderer.asset";
        var rp = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(assetPath);
        if (rp == null)
        {
            rp = UniversalRenderPipelineAsset.Create();
            AssetDatabase.CreateAsset(rp, assetPath);
            rp.LoadBuiltinRendererData();                 // saves Assets/UniversalRenderer.asset
            AssetDatabase.SaveAssets();
            AssetDatabase.MoveAsset("Assets/UniversalRenderer.asset", rendererPath);
        }

        var so = new SerializedObject(rp);
        Set(so, "m_ShadowDistance", 120f);                // the camera sits ~60 units above the arena
        Set(so, "m_ShadowCascadeCount", 1);
        Set(so, "m_MainLightShadowsSupported", true);
        Set(so, "m_MainLightShadowmapResolution", 2048);
        Set(so, "m_SoftShadowsSupported", true);
        Set(so, "m_MSAA", 4);
        Set(so, "m_SupportsHDR", false);
        so.ApplyModifiedPropertiesWithoutUndo();

        GraphicsSettings.defaultRenderPipeline = rp;
        for (int i = 0; i < QualitySettings.names.Length; i++)
        {
            QualitySettings.SetQualityLevel(i, false);
            QualitySettings.renderPipeline = null;        // every quality level uses the default asset
        }
    }

    static void Set(SerializedObject so, string name, object value)
    {
        var p = so.FindProperty(name) ?? throw new Exception($"{so.targetObject.GetType().Name}.{name} not found");
        switch (value)
        {
            case float f: p.floatValue = f; break;
            case int i: p.intValue = i; break;
            case bool b: p.boolValue = b; break;
        }
    }

    static void ConfigurePlayer()
    {
        PlayerSettings.companyName = "Roadways";
        PlayerSettings.productName = "Roadways Bus Game";
        PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.roadways.busjam");
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        // ARM64 per spec, plus ARMv7 so 32-bit-only phones can install it too
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64 | AndroidArchitecture.ARMv7;
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
        PlayerSettings.colorSpace = ColorSpace.Linear;
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
    }

    // ------------------------------------------------------------------ materials

    class Mats
    {
        public readonly Material toy, white, marking, bayFill, lot, strip, track, curb, plaza, grass, leaf, trunk,
            roofGlass, wood, gridLine, particles, yellow, signBlue, coral, details, blobShadow, chevron;

        public Mats()
        {
            toy = Lit("ToyPlastic_Mat", Color.white, 0.65f, true);
            white = Lit("WhitePlastic_Mat", Color.white, 0.6f);
            yellow = Lit("YellowPlastic_Mat", Hex("#FAD126"), 0.6f);
            signBlue = Lit("SignBlue_Mat", Hex("#2E8CFA"), 0.6f);
            marking = Unlit("Marking_Mat", Hex("#DCE2EE"));
            gridLine = Unlit("GridLine_Mat", Hex("#CDD5E8"));
            bayFill = Lit("BayFill_Mat", Ground(Hex("#7A8191")), 0f, true);
            lot = Lit("LotFloor_Mat", Ground(Hex("#DCE3F2")), 0f);
            strip = Lit("StripRoad_Mat", Ground(Hex("#6D7382")), 0.1f);
            track = Lit("QueueTrack_Mat", Ground(Hex("#6A707E")), 0.1f);
            curb = Lit("Curb_Mat", Ground(Hex("#E6EAF2")), 0.2f);
            plaza = Lit("Plaza_Mat", Ground(Hex("#EDF0F7")), 0f);
            grass = Lit("Grass_Mat", Ground(Hex("#8FD872")), 0f);
            leaf = Lit("Leaf_Mat", Hex("#38B848"), 0.3f);
            coral = Lit("UmbrellaCoral_Mat", Hex("#FF6F61"), 0.5f);
            chevron = Unlit("Chevron_Mat", Hex("#FAD126"));
            trunk = Lit("Trunk_Mat", Hex("#9A6A45"), 0.2f);
            roofGlass = Lit("ShelterGlass_Mat", Hex("#5FB4F8"), 0.9f);
            wood = Lit("Bench_Mat", Hex("#D99A5A"), 0.35f);
            particles = new Material(Shader.Find("Universal Render Pipeline/Particles/Lit"));
            particles = SaveMaterial(particles, "Particles_Mat");
            particles.SetColor("_BaseColor", Color.white);

            // vehicle trim: one material, finishes picked per texel (colour, smoothness, glow)
            details = Lit("VehicleDetails_Mat", Color.white, 1f, true);   // _Smoothness scales the gloss map's alpha
            details.SetTexture("_BaseMap", AtlasTexture("VehicleAtlas_Base", true, t => t.glows ? Color.black : Hex(t.color)));
            details.SetTexture("_MetallicGlossMap", AtlasTexture("VehicleAtlas_Gloss", false, t => new Color(0f, 0f, 0f, t.smoothness)));
            details.EnableKeyword("_METALLICSPECGLOSSMAP");
            details.SetTexture("_EmissionMap", AtlasTexture("VehicleAtlas_Glow", true, t => t.glows ? Hex(t.color) : Color.black));
            details.SetColor("_EmissionColor", Color.white);
            details.EnableKeyword("_EMISSION");
            details.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            EditorUtility.SetDirty(details);

            // soft round contact shadow under each stickman
            var c = new Vector2(32f, 32f);
            var blob = SaveTexture("BlobShadow", 64, (x, y) =>
            {
                float a = Mathf.Clamp01((1f - (new Vector2(x + 0.5f, y + 0.5f) - c).magnitude / 31f) / 0.6f);
                return new Color(0f, 0f, 0f, a * a * (3f - 2f * a));
            }, true, FilterMode.Bilinear);
            blobShadow = Unlit("BlobShadow_Mat", new Color(0f, 0f, 0f, 0.25f));
            blobShadow.SetTexture("_BaseMap", blob);
            blobShadow.SetFloat("_Surface", 1f);
            blobShadow.SetFloat("_Blend", 0f);
            blobShadow.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            blobShadow.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            blobShadow.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            blobShadow.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            blobShadow.SetFloat("_ZWrite", 0f);
            blobShadow.SetOverrideTag("RenderType", "Transparent");
            blobShadow.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            blobShadow.renderQueue = (int)RenderQueue.Transparent;
            EditorUtility.SetDirty(blobShadow);
        }

        static Texture2D AtlasTexture(string name, bool srgb, Func<(string color, float smoothness, bool glows), Color> texel) =>
            SaveTexture(name, 4, (x, y) => y * 4 + x < AtlasTexels.Length ? texel(AtlasTexels[y * 4 + x]) : Color.black, srgb, FilterMode.Point);

        static Material Lit(string name, Color c, float smoothness, bool instancing = false)
        {
            var m = SaveMaterial(new Material(Shader.Find("Universal Render Pipeline/Lit")), name);
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", smoothness);
            m.SetFloat("_Metallic", 0f);
            m.enableInstancing = instancing;
            EditorUtility.SetDirty(m);
            return m;
        }

        static Material Unlit(string name, Color c)
        {
            var m = SaveMaterial(new Material(Shader.Find("Universal Render Pipeline/Unlit")), name);
            m.SetColor("_BaseColor", c);
            m.enableInstancing = true;
            EditorUtility.SetDirty(m);
            return m;
        }

        /// The albedo that shows up as `seen` on flat ground under this scene's sun and ambient light.
        static Color Ground(Color seen)
        {
            Color s = seen.linear, amb = Ambient.linear;
            Color sun = SunColor.linear * (SunIntensity * Mathf.Sin(SunEuler.x * Mathf.Deg2Rad));
            return new Color(s.r / (amb.r + sun.r), s.g / (amb.g + sun.g), s.b / (amb.b + sun.b)).gamma;
        }
    }

    // Vehicle detail atlas (4x4): one texel per finish, so all of a vehicle's trim draws with one material.
    const int TxDark = 0, TxGlass = 1, TxChrome = 2, TxHubcap = 3, TxHeadlight = 4, TxTaillight = 5, TxTire = 6, TxWhite = 7;
    static readonly (string color, float smoothness, bool glows)[] AtlasTexels =
    {
        ("#1B2230", 0.35f, false), ("#1E2430", 0.9f, false), ("#C9D1DC", 0.85f, false), ("#F5F7FA", 0.8f, false),
        ("#FFF6D6", 0.5f, true), ("#FF3B30", 0.5f, true), ("#1C1E24", 0.2f, false), ("#FFFFFF", 0.6f, false),
    };

    static Texture2D SaveTexture(string name, int size, Func<int, int, Color> pixel, bool srgb, FilterMode filter)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, !srgb);
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
            pixels[y * size + x] = pixel(x, y);
        tex.SetPixels(pixels);
        string path = $"{MatDir}/{name}.png";
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);

        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = srgb;
        importer.mipmapEnabled = false;
        importer.filterMode = filter;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.alphaIsTransparency = filter != FilterMode.Point;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    static Material SaveMaterial(Material fresh, string name)
    {
        string path = $"{MatDir}/{name}.mat";
        var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(fresh, path);
            return fresh;
        }
        Object.DestroyImmediate(fresh);
        return existing;
    }

    static Material OutlineFontMaterial(TMP_FontAsset font)
    {
        // the "<font> - <name>" prefix lets TMP list it as a preset of this font
        string path = $"{MatDir}/LiberationSans SDF - HUD Outline.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(font.material);
            AssetDatabase.CreateAsset(m, path);
        }
        m.SetFloat("_FaceDilate", 0.2f);
        m.SetFloat("_OutlineWidth", 0.3f);
        m.SetColor("_OutlineColor", Navy);
        m.EnableKeyword("UNDERLAY_ON");
        m.SetColor("_UnderlayColor", new Color(0.12f, 0.14f, 0.2f, 0.6f));
        m.SetFloat("_UnderlayOffsetX", 0f);
        m.SetFloat("_UnderlayOffsetY", -0.9f);
        m.SetFloat("_UnderlayDilate", 0.35f);
        m.SetFloat("_UnderlaySoftness", 0.1f);
        EditorUtility.SetDirty(m);
        return m;
    }

    // ------------------------------------------------------------------ mesh kit

    static Mesh Primitive(PrimitiveType type)
    {
        var go = GameObject.CreatePrimitive(type);
        var mesh = go.GetComponent<MeshFilter>().sharedMesh;
        Object.DestroyImmediate(go);
        return mesh;
    }

    static CombineInstance Part(Mesh mesh, Vector3 pos, Quaternion rot, Vector3 scale) =>
        new CombineInstance { mesh = mesh, transform = Matrix4x4.TRS(pos, rot, scale) };

    static CombineInstance Part(Mesh mesh, Vector3 pos) => Part(mesh, pos, Quaternion.identity, Vector3.one);

    static Mesh Combine(string name, IEnumerable<CombineInstance> parts)
    {
        var mesh = new Mesh();
        mesh.CombineMeshes(parts.ToArray(), true, true);
        mesh.RecalculateBounds();
        return SaveMesh(mesh, name);
    }

    static Mesh SaveMesh(Mesh mesh, string name)
    {
        mesh.name = name;
        string path = $"{MeshDir}/{name}.asset";
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }
        existing.Clear();
        EditorUtility.CopySerialized(mesh, existing);
        Object.DestroyImmediate(mesh);
        return existing;
    }

    /// Box with every edge and corner rounded by `radius`; smooth normals catch the "toy plastic" highlight.
    static Mesh RoundedBox(Vector3 size, float radius, int seg = 3)
    {
        Vector3 half = size * 0.5f;
        radius = Mathf.Min(radius, Mathf.Min(half.x, Mathf.Min(half.y, half.z)));
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var tris = new List<int>();
        Vector3[] faces = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        foreach (var n in faces)
        {
            Vector3 v = Mathf.Abs(n.y) > 0.5f ? Vector3.forward : Vector3.up;
            Vector3 u = Vector3.Cross(n, v);                       // u right, v up when seen from outside
            float[] su = EdgeSamples(Mathf.Abs(Vector3.Dot(half, u)), radius, seg);
            float[] sv = EdgeSamples(Mathf.Abs(Vector3.Dot(half, v)), radius, seg);
            float hn = Mathf.Abs(Vector3.Dot(half, n));
            int start = verts.Count;
            foreach (float b in sv)
            foreach (float a in su)
            {
                Vector3 p = n * hn + u * a + v * b;
                var inner = new Vector3(
                    Mathf.Clamp(p.x, -half.x + radius, half.x - radius),
                    Mathf.Clamp(p.y, -half.y + radius, half.y - radius),
                    Mathf.Clamp(p.z, -half.z + radius, half.z - radius));
                Vector3 dir = p - inner;
                Vector3 nn = dir.sqrMagnitude > 1e-12f ? dir.normalized : n;
                verts.Add(inner + nn * radius);
                normals.Add(nn);
            }
            int cols = su.Length;
            for (int j = 0; j < sv.Length - 1; j++)
            for (int i = 0; i < cols - 1; i++)
            {
                int a0 = start + j * cols + i, a1 = a0 + 1, b0 = a0 + cols, b1 = b0 + 1;
                tris.AddRange(new[] { a0, b0, b1, a0, b1, a1 });
            }
        }
        var mesh = new Mesh();
        mesh.SetVertices(verts);
        mesh.SetNormals(normals);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    // Grid lines across one face, bunched into the rounded bands at both ends.
    static float[] EdgeSamples(float h, float r, int seg)
    {
        var s = new List<float>();
        for (int k = 0; k <= seg; k++) s.Add(-h + r - r * Mathf.Cos(k * Mathf.PI * 0.5f / seg));
        for (int k = 0; k <= seg; k++) s.Add(h - r + r * Mathf.Sin(k * Mathf.PI * 0.5f / seg));
        return s.ToArray();
    }

    /// Flat, upward-facing convex polygons given clockwise (seen from above) in (x, z).
    static Mesh FlatPolygons(IEnumerable<IList<Vector2>> polys, float y = 0f)
    {
        var verts = new List<Vector3>();
        var tris = new List<int>();
        foreach (var poly in polys)
        {
            int start = verts.Count;
            foreach (var p in poly) verts.Add(new Vector3(p.x, y, p.y));
            for (int i = 1; i < poly.Count - 1; i++) tris.AddRange(new[] { start, start + i, start + i + 1 });
        }
        var mesh = new Mesh();
        mesh.SetVertices(verts);
        mesh.SetNormals(Enumerable.Repeat(Vector3.up, verts.Count).ToList());
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    static Vector2[] Rect2(float cx, float cz, float w, float l) => new[]
    {
        new Vector2(cx - w / 2, cz - l / 2), new Vector2(cx - w / 2, cz + l / 2),
        new Vector2(cx + w / 2, cz + l / 2), new Vector2(cx + w / 2, cz - l / 2),
    };

    /// Arrow pointing +Z: a shaft plus a triangular head.
    static Vector2[][] ArrowShape(float width, float length)
    {
        float hl = length / 2f, shaft = width * 0.38f, neck = length * 0.04f;
        return new[]
        {
            new[] { new Vector2(-shaft / 2, -hl), new Vector2(-shaft / 2, neck), new Vector2(shaft / 2, neck), new Vector2(shaft / 2, -hl) },
            new[] { new Vector2(-width / 2, neck), new Vector2(0f, hl), new Vector2(width / 2, neck) },
        };
    }

    /// Clockwise outline of a rounded rectangle centred on the origin, in (x, z).
    static List<Vector2> RoundedRectOutline(float w, float l, float r, int seg = 6)
    {
        var pts = new List<Vector2>();
        Vector2[] centers =
        {
            new Vector2(w / 2 - r, l / 2 - r), new Vector2(w / 2 - r, -l / 2 + r),
            new Vector2(-w / 2 + r, -l / 2 + r), new Vector2(-w / 2 + r, l / 2 - r),
        };
        for (int c = 0; c < 4; c++)
        for (int k = 0; k <= seg; k++)
        {
            float a = (90f - 90f * c - 90f * k / seg) * Mathf.Deg2Rad;
            pts.Add(centers[c] + r * new Vector2(Mathf.Cos(a), Mathf.Sin(a)));
        }
        return pts;
    }

    static Mesh RoundedRectRing(float w, float l, float r, float thickness, float y = 0f)
    {
        var outer = RoundedRectOutline(w, l, r);
        var inner = RoundedRectOutline(w - 2 * thickness, l - 2 * thickness, Mathf.Max(0.01f, r - thickness));
        var verts = new List<Vector3>();
        var tris = new List<int>();
        int n = outer.Count;
        for (int i = 0; i < n; i++)
        {
            verts.Add(new Vector3(outer[i].x, y, outer[i].y));
            verts.Add(new Vector3(inner[i].x, y, inner[i].y));
        }
        for (int i = 0; i < n; i++)
        {
            int o0 = 2 * i, i0 = o0 + 1, o1 = 2 * ((i + 1) % n), i1 = o1 + 1;
            tris.AddRange(new[] { o0, o1, i1, o0, i1, i0 });
        }
        var mesh = new Mesh();
        mesh.SetVertices(verts);
        mesh.SetNormals(Enumerable.Repeat(Vector3.up, verts.Count).ToList());
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    static Mesh RoundedRectFill(float w, float l, float r, float y = 0f) => FlatPolygons(new[] { RoundedRectOutline(w, l, r) }, y);

    /// Convex polygons (clockwise from above, in x/z) raised into prisms from y0 to y1: top caps plus outward walls.
    static Mesh Extrude(IEnumerable<IList<Vector2>> polys, float y0, float y1)
    {
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var tris = new List<int>();
        foreach (var poly in polys)
        {
            int start = verts.Count;
            foreach (var p in poly)
            {
                verts.Add(new Vector3(p.x, y1, p.y));
                normals.Add(Vector3.up);
            }
            for (int i = 1; i < poly.Count - 1; i++) tris.AddRange(new[] { start, start + i, start + i + 1 });

            for (int i = 0; i < poly.Count; i++)
            {
                Vector2 a = poly[i], b = poly[(i + 1) % poly.Count], d = b - a;
                var outward = new Vector3(-d.y, 0f, d.x).normalized;   // left of travel is outside for a clockwise outline
                int w = verts.Count;
                verts.AddRange(new[] { new Vector3(a.x, y0, a.y), new Vector3(a.x, y1, a.y), new Vector3(b.x, y1, b.y), new Vector3(b.x, y0, b.y) });
                normals.AddRange(Enumerable.Repeat(outward, 4));
                tris.AddRange(new[] { w + 3, w + 2, w + 1, w + 3, w + 1, w });
            }
        }
        var mesh = new Mesh();
        mesh.SetVertices(verts);
        mesh.SetNormals(normals);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    /// Upward-facing square of half-size `half` at height y, with 0..1 UVs.
    static Mesh Quad(float half, float y)
    {
        var mesh = new Mesh();
        mesh.SetVertices(new List<Vector3> { new Vector3(-half, y, -half), new Vector3(-half, y, half), new Vector3(half, y, half), new Vector3(half, y, -half) });
        mesh.SetUVs(0, new List<Vector2> { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) });
        mesh.SetNormals(Enumerable.Repeat(Vector3.up, 4).ToList());
        mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    /// A low cone whose panels alternate between submesh 0 and 1 (umbrella canopy).
    static Mesh StripedCone(int panels, float radius, float rimY, float apexY)
    {
        var verts = new List<Vector3>();
        var stripes = new[] { new List<int>(), new List<int>() };
        for (int i = 0; i < panels; i++)
        {
            float a0 = i * Mathf.PI * 2f / panels, a1 = (i + 1) * Mathf.PI * 2f / panels;
            int start = verts.Count;
            verts.Add(new Vector3(0f, apexY, 0f));
            verts.Add(new Vector3(Mathf.Cos(a1) * radius, rimY, Mathf.Sin(a1) * radius));
            verts.Add(new Vector3(Mathf.Cos(a0) * radius, rimY, Mathf.Sin(a0) * radius));
            stripes[i % 2].AddRange(new[] { start, start + 1, start + 2 });
        }
        var mesh = new Mesh { subMeshCount = 2 };
        mesh.SetVertices(verts);
        mesh.SetTriangles(stripes[0], 0);
        mesh.SetTriangles(stripes[1], 1);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    /// A "V" pointing toward -z (toward the bays), as two convex arms, clockwise from above.
    static Vector2[][] ChevronShape(float halfWidth, float rise, float thickness) => new[]
    {
        new[] { new Vector2(-halfWidth, rise / 2), new Vector2(-halfWidth, rise / 2 + thickness), new Vector2(0f, -rise / 2 + thickness), new Vector2(0f, -rise / 2) },
        new[] { new Vector2(0f, -rise / 2), new Vector2(0f, -rise / 2 + thickness), new Vector2(halfWidth, rise / 2 + thickness), new Vector2(halfWidth, rise / 2) },
    };

    /// Copy of `mesh` whose every vertex samples one texel of the vehicle detail atlas.
    static Mesh Tint(Mesh mesh, int texel)
    {
        var copy = Object.Instantiate(mesh);
        var uv = new Vector2((texel % 4 + 0.5f) / 4f, (texel / 4 + 0.5f) / 4f);
        copy.uv = Enumerable.Repeat(uv, copy.vertexCount).ToArray();
        return copy;
    }

    /// Builds raised strips along a centreline: top faces plus vertical side walls.
    class RibbonBuilder
    {
        readonly List<Vector3> center = new List<Vector3>(), left = new List<Vector3>();
        readonly List<Vector3> verts = new List<Vector3>();
        readonly List<int> tris = new List<int>();

        public RibbonBuilder(IList<Vector3> points)
        {
            for (int i = 0; i < points.Count; i++)
            {
                Vector3 d = points[Mathf.Min(i + 1, points.Count - 1)] - points[Mathf.Max(i - 1, 0)];
                d.y = 0f;
                center.Add(points[i]);
                left.Add(Vector3.Cross(d.normalized, Vector3.up));
            }
        }

        /// Top face between lateral offsets a < b (measured to the left) at height y, with walls down to 0.
        public void Strip(float a, float b, float y)
        {
            int start = verts.Count;
            for (int i = 0; i < center.Count; i++)
            {
                verts.Add(center[i] + left[i] * a + Vector3.up * y);   // right edge
                verts.Add(center[i] + left[i] * b + Vector3.up * y);   // left edge
            }
            for (int i = 0; i < center.Count - 1; i++)
            {
                int r0 = start + 2 * i, l0 = r0 + 1, r1 = r0 + 2, l1 = r0 + 3;
                tris.AddRange(new[] { l0, l1, r1, l0, r1, r0 });
            }
            Wall(a, y);
            Wall(b, y);
        }

        void Wall(float offset, float y)
        {
            for (int side = 0; side < 2; side++)
            {
                int start = verts.Count;
                for (int i = 0; i < center.Count; i++)
                {
                    verts.Add(center[i] + left[i] * offset);
                    verts.Add(center[i] + left[i] * offset + Vector3.up * y);
                }
                for (int i = 0; i < center.Count - 1; i++)
                {
                    int b0 = start + 2 * i, t0 = b0 + 1, b1 = b0 + 2, t1 = b0 + 3;
                    if (side == 0) tris.AddRange(new[] { b0, t0, t1, b0, t1, b1 });
                    else tris.AddRange(new[] { b0, t1, t0, b0, b1, t1 });
                }
            }
        }

        public Mesh Build()
        {
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }

    static MeshRenderer MeshObject(string name, Transform parent, Mesh mesh, Material mat, bool castShadows = true)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        return r;
    }

    static GameObject SavePrefab(GameObject root, string name)
    {
        var prefab = PrefabUtility.SaveAsPrefabAsset(root, $"{PrefabDir}/{name}.prefab");
        Object.DestroyImmediate(root);
        return prefab;
    }

    // ------------------------------------------------------------------ characters & vehicles

    static StickmanAnimator BuildStickman(Mats m)
    {
        var capsule = Primitive(PrimitiveType.Capsule);
        var sphere = Primitive(PrimitiveType.Sphere);
        var root = new GameObject("Stickman");
        var anim = root.AddComponent<StickmanAnimator>();

        // the crowd uses blob shadows instead of real-time ones: cheaper, and they never flicker
        var body = new GameObject("Body").transform;
        body.SetParent(root.transform, false);
        var bodyMesh = Combine("Stickman_Body", new[]
        {
            Part(capsule, new Vector3(0f, 0.46f, 0f), Quaternion.identity, new Vector3(0.38f, 0.26f, 0.36f)),   // torso
            Part(sphere, new Vector3(0f, 0.88f, 0.01f), Quaternion.identity, Vector3.one * 0.42f),             // chibi head
            Part(RoundedBox(new Vector3(0.26f, 0.24f, 0.12f), 0.05f), new Vector3(0f, 0.5f, -0.17f)),          // backpack
        });
        var bodyRenderer = MeshObject("BodyMesh", body, bodyMesh, m.toy, false);

        // stubby arms share a shoulder pivot; twisting it swings them in opposition
        var arms = new GameObject("Arms").transform;
        arms.SetParent(body, false);
        arms.localPosition = new Vector3(0f, 0.55f, 0f);
        var armMesh = Combine("Stickman_Arms", new[]
        {
            Part(capsule, new Vector3(-0.22f, -0.08f, 0f), Quaternion.Euler(0f, 0f, -14f), new Vector3(0.12f, 0.14f, 0.12f)),
            Part(capsule, new Vector3(0.22f, -0.08f, 0f), Quaternion.Euler(0f, 0f, 14f), new Vector3(0.12f, 0.14f, 0.12f)),
        });
        var armRenderer = MeshObject("ArmsMesh", arms, armMesh, m.toy, false);

        // legs hang from a hip pivot so the animator can swing them
        var legMesh = Combine("Stickman_Leg", new[] { Part(capsule, new Vector3(0f, -0.12f, 0f), Quaternion.identity, new Vector3(0.14f, 0.12f, 0.14f)) });
        Transform Leg(string name, float x, out MeshRenderer r)
        {
            var hip = new GameObject(name).transform;
            hip.SetParent(root.transform, false);
            hip.localPosition = new Vector3(x, 0.24f, 0f);
            r = MeshObject("Mesh", hip, legMesh, m.toy, false);
            return hip;
        }

        MeshObject("BlobShadow", root.transform, SaveMesh(Quad(0.3f, 0.01f), "Stickman_BlobShadow"), m.blobShadow, false);

        anim.body = body;
        anim.arms = arms;
        anim.leftLeg = Leg("LegL", -0.09f, out var leftRenderer);
        anim.rightLeg = Leg("LegR", 0.09f, out var rightRenderer);
        anim.renderers = new Renderer[] { bodyRenderer, armRenderer, leftRenderer, rightRenderer };
        return SavePrefab(root, "Stickman_Prefab").GetComponent<StickmanAnimator>();
    }

    /// One wheel for every vehicle: dark tire, glossy white hubcaps with a dark cross so the spin shows.
    static Mesh BuildWheelMesh()
    {
        var cylinder = Primitive(PrimitiveType.Cylinder);
        var spoke = RoundedBox(new Vector3(0.012f, 0.17f, 0.035f), 0.006f);
        float r = VehicleSpecs.WheelRadius, halfWidth = 0.07f;
        var axle = Quaternion.Euler(0f, 0f, 90f);   // the cylinder's Y axis becomes X
        var parts = new List<CombineInstance> { Part(Tint(cylinder, TxTire), Vector3.zero, axle, new Vector3(2f * r, halfWidth, 2f * r)) };
        foreach (float sx in new[] { -1f, 1f })
        {
            parts.Add(Part(Tint(cylinder, TxHubcap), new Vector3(sx * (halfWidth + 0.004f), 0f, 0f), axle, new Vector3(r * 1.15f, 0.006f, r * 1.15f)));
            parts.Add(Part(Tint(spoke, TxDark), new Vector3(sx * (halfWidth + 0.012f), 0f, 0f), Quaternion.identity, Vector3.one));
            parts.Add(Part(Tint(spoke, TxDark), new Vector3(sx * (halfWidth + 0.012f), 0f, 0f), Quaternion.Euler(90f, 0f, 0f), Vector3.one));
        }
        return Combine("Vehicle_Wheel", parts);
    }

    static VehicleController BuildVehicle(VehicleType type, Mats m, Mesh wheelMesh, Sprites s, TMP_FontAsset font, Material outlineFont)
    {
        string name = type.ToString();
        Vector3 size = VehicleSpecs.BodySize(type);
        float w = size.x, h = size.y, l = size.z;
        float wheelR = VehicleSpecs.WheelRadius, chassisBottom = 0.14f, chassisTop = chassisBottom + h * 0.4f;
        float chassisY = (chassisBottom + chassisTop) / 2f;
        float cabinH = h - chassisTop;
        float cabinL = l * (type == VehicleType.Car ? 0.58f : type == VehicleType.Van ? 0.8f : 0.93f);
        float cabinZ = l * (type == VehicleType.Car ? -0.05f : type == VehicleType.Van ? 0.06f : 0f);
        float cabinW = w * 0.86f, cabinR = 0.1f;
        float cabinY = chassisTop + cabinH / 2f - 0.03f;   // the cabin box dips 6 cm into the chassis; its top is the roof at h
        float axle = l / 2f - (type == VehicleType.Bus ? 0.55f : 0.38f);

        var root = new GameObject(name) { layer = VehicleLayer };
        var vc = root.AddComponent<VehicleController>();
        vc.type = type;
        var box = root.AddComponent<BoxCollider>();
        var cs = VehicleSpecs.ColliderSize(type);
        box.size = cs;
        box.center = new Vector3(0f, cs.y / 2f, 0f);

        var visual = new GameObject("Visual").transform;
        visual.SetParent(root.transform, false);

        // painted body: low chassis, bevelled cabin, mirrors
        var mirror = RoundedBox(new Vector3(0.1f, 0.07f, 0.06f), 0.025f);
        var bodyParts = new List<CombineInstance>
        {
            Part(RoundedBox(new Vector3(w, chassisTop - chassisBottom + 0.06f, l), 0.12f), new Vector3(0f, chassisY, 0f)),
            Part(RoundedBox(new Vector3(cabinW, cabinH + 0.06f, cabinL), cabinR), new Vector3(0f, cabinY, cabinZ)),
            Part(mirror, new Vector3(-(w / 2f + 0.03f), chassisTop + 0.05f, cabinZ + cabinL / 2f - 0.08f)),
            Part(mirror, new Vector3(w / 2f + 0.03f, chassisTop + 0.05f, cabinZ + cabinL / 2f - 0.08f)),
        };

        // everything else samples the detail atlas, so it draws with one material
        var cylinder = Primitive(PrimitiveType.Cylinder);
        var details = new List<CombineInstance>();
        void Detail(Mesh mesh, int texel, Vector3 pos, Quaternion rot, Vector3 scale) => details.Add(Part(Tint(mesh, texel), pos, rot, scale));
        void Box(Vector3 boxSize, float radius, int texel, Vector3 pos) => Detail(RoundedBox(boxSize, radius), texel, pos, Quaternion.identity, Vector3.one);

        // dark glass: windshield, rear window, side strips split evenly (1 per side on a car, 2 on a van, 4 on a bus)
        float glassY = cabinY + 0.02f, glassH = cabinH * 0.52f;
        Box(new Vector3(cabinW - 2f * cabinR, glassH * 1.05f, 0.02f), 0.008f, TxGlass, new Vector3(0f, glassY, cabinZ + cabinL / 2f + 0.004f));
        Box(new Vector3(cabinW - 2f * cabinR, glassH, 0.02f), 0.008f, TxGlass, new Vector3(0f, glassY, cabinZ - cabinL / 2f - 0.004f));
        int panes = type == VehicleType.Car ? 1 : type == VehicleType.Van ? 2 : 4;
        float runStart = cabinZ - cabinL / 2f + cabinR + 0.05f, run = cabinL - 2f * cabinR - 0.1f, gap = 0.06f;
        float paneL = (run - gap * (panes - 1)) / panes;
        foreach (float sx in new[] { -1f, 1f })
            for (int i = 0; i < panes; i++)
                Box(new Vector3(0.02f, glassH, paneL), 0.008f, TxGlass, new Vector3(sx * (cabinW / 2f + 0.004f), glassY, runStart + paneL / 2f + i * (paneL + gap)));

        // nose: dark grille with chrome bars and warm headlights; tail: red lights; chrome bumpers at both ends
        Box(new Vector3(w * 0.46f, 0.12f, 0.04f), 0.02f, TxDark, new Vector3(0f, chassisY - 0.01f, l / 2f + 0.005f));
        foreach (float dy in new[] { -0.035f, 0.015f })
            Box(new Vector3(w * 0.42f, 0.018f, 0.03f), 0.008f, TxChrome, new Vector3(0f, chassisY + dy, l / 2f + 0.02f));
        foreach (float sx in new[] { -1f, 1f })
        {
            Box(new Vector3(0.15f, 0.08f, 0.04f), 0.03f, TxHeadlight, new Vector3(sx * w * 0.34f, chassisY + 0.01f, l / 2f + 0.008f));
            Box(new Vector3(0.15f, 0.07f, 0.04f), 0.025f, TxTaillight, new Vector3(sx * w * 0.34f, chassisY + 0.02f, -l / 2f - 0.008f));
        }
        foreach (float sz in new[] { -1f, 1f })
            Box(new Vector3(w * 0.94f, 0.09f, 0.08f), 0.035f, TxChrome, new Vector3(0f, chassisBottom + 0.02f, sz * (l / 2f + 0.015f)));

        // wheel wells: dark discs on the body sides that show as arches around each tire
        foreach (float sx in new[] { -1f, 1f })
        foreach (float sz in new[] { -1f, 1f })
            Detail(cylinder, TxDark, new Vector3(sx * (w / 2f + 0.003f), wheelR - 0.02f, sz * axle), Quaternion.Euler(0f, 0f, 90f), new Vector3(0.5f, 0.01f, 0.5f));

        // raised roof arrow (shaft + head) on a slightly larger navy backing
        float arrowW = w * 0.56f, arrowL = Mathf.Min(cabinL * 0.78f, w * 0.95f);
        Detail(Extrude(ArrowShape(arrowW * 1.24f, arrowL * 1.18f), h - 0.01f, h + 0.02f), TxDark, new Vector3(0f, 0f, cabinZ), Quaternion.identity, Vector3.one);
        Detail(Extrude(ArrowShape(arrowW, arrowL), h - 0.01f, h + 0.03f), TxWhite, new Vector3(0f, 0f, cabinZ), Quaternion.identity, Vector3.one);

        vc.bodyRenderer = MeshObject("Body", visual, Combine($"{name}_Body", bodyParts), m.toy);
        MeshObject("Details", visual, Combine($"{name}_Details", details), m.details, false);

        // four separate wheels so they can roll
        vc.wheels = new Transform[4];
        int k = 0;
        foreach (float sz in new[] { 1f, -1f })
        foreach (float sx in new[] { -1f, 1f })
        {
            var wheel = MeshObject($"Wheel_{(sz > 0f ? "F" : "R")}{(sx < 0f ? "L" : "R")}", visual, wheelMesh, m.details, false);
            wheel.transform.localPosition = new Vector3(sx * (w / 2f - 0.05f), wheelR, sz * axle);   // tread just proud of the body side
            vc.wheels[k++] = wheel.transform;
        }

        vc.visual = visual;
        vc.box = box;
        vc.seatCounter = BuildSeatCounter(root.transform, s, font, outlineFont);
        return SavePrefab(root, $"{name}_Prefab").GetComponent<VehicleController>();
    }

    /// World-space pill over a vehicle: white rim, vehicle-colored face, outlined count of empty seats.
    static SeatCounterUI BuildSeatCounter(Transform parent, Sprites s, TMP_FontAsset font, Material outlineFont)
    {
        var go = new GameObject("SeatCounter", typeof(RectTransform), typeof(Canvas));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.sizeDelta = new Vector2(140f, 90f);
        rt.localPosition = new Vector3(0f, 1.45f, 0f);
        rt.localScale = Vector3.one * 0.01f;   // one canvas unit is a centimetre
        var canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 5;

        var counter = go.AddComponent<SeatCounterUI>();
        counter.badge = NewRect("Badge", rt);
        Place(counter.badge, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(130f, 78f));
        var rim = NewImage("Rim", counter.badge, s.rounded, Color.white, 1.25f);
        Stretch(rim.rectTransform);
        counter.pill = NewImage("Pill", counter.badge, s.rounded, Color.white, 1.4f);
        Stretch(counter.pill.rectTransform, 7f, 7f, 7f, 7f);
        counter.label = NewText("EmptySeats", counter.badge, "4", 58f, Color.white, font, outlineFont);
        Stretch(counter.label.rectTransform);
        go.SetActive(false);
        return counter;
    }

    static ParticleSystem BuildConfetti(Mats m)
    {
        var go = new GameObject("Confetti_FX");
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 1f;
        main.loop = false;
        main.playOnAwake = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.9f, 1.4f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(5f, 9f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.22f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.gravityModifier = 1.6f;
        main.maxParticles = 100;
        main.stopAction = ParticleSystemStopAction.Destroy;

        var gradient = new Gradient { mode = GradientMode.Fixed };
        var palette = Enum.GetValues(typeof(VehicleColor)).Cast<VehicleColor>().Take(8).ToArray();   // gradients hold 8 keys
        gradient.SetKeys(
            palette.Select((c, i) => new GradientColorKey(ColorPalette.Get(c), (i + 1) / (float)palette.Length)).ToArray(),
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
        main.startColor = new ParticleSystem.MinMaxGradient(gradient) { mode = ParticleSystemGradientMode.RandomColor };

        var emission = ps.emission;
        emission.rateOverTime = 0f;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)45) });

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 35f;
        shape.radius = 0.3f;
        shape.rotation = new Vector3(-90f, 0f, 0f);   // emit upward

        var spin = ps.rotationOverLifetime;
        spin.enabled = true;
        spin.z = new ParticleSystem.MinMaxCurve(-6f, 6f);

        var drag = ps.limitVelocityOverLifetime;
        drag.enabled = true;
        drag.drag = 1.5f;

        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = m.particles;
        r.renderMode = ParticleSystemRenderMode.Billboard;
        return SavePrefab(go, "Confetti_FX").GetComponent<ParticleSystem>();
    }

    static ParticleSystem BuildImpact(Mats m)
    {
        var go = new GameObject("Impact_FX");
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 0.5f;
        main.loop = false;
        main.playOnAwake = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.25f, 0.4f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(1.5f, 3f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.14f, 0.26f);
        main.startColor = Color.white;
        main.maxParticles = 20;
        main.stopAction = ParticleSystemStopAction.Destroy;

        var emission = ps.emission;
        emission.rateOverTime = 0f;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)9) });

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.1f;

        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 1f, 1f, 0f));

        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = m.particles;
        r.renderMode = ParticleSystemRenderMode.Mesh;
        r.mesh = Primitive(PrimitiveType.Sphere);
        return SavePrefab(go, "Impact_FX").GetComponent<ParticleSystem>();
    }

    /// Low puff of soft grey balls that roll out along the ground when a vehicle brakes or pulls away.
    static ParticleSystem BuildDust(Mats m)
    {
        var go = new GameObject("Dust_FX");
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 0.4f;
        main.loop = false;
        main.playOnAwake = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.35f, 0.6f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.5f, 1.4f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.16f, 0.3f);
        main.startColor = new ParticleSystem.MinMaxGradient(Hex("#E6EAF2"), Hex("#C9D0DD"));
        main.gravityModifier = -0.1f;   // drifts up a little
        main.maxParticles = 20;
        main.stopAction = ParticleSystemStopAction.Destroy;

        var emission = ps.emission;
        emission.rateOverTime = 0f;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)10) });

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Circle;
        shape.radius = 0.35f;
        shape.rotation = new Vector3(90f, 0f, 0f);   // flat on the ground, puffing outward

        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.6f), new Keyframe(0.25f, 1f), new Keyframe(1f, 0f)));

        var drag = ps.limitVelocityOverLifetime;
        drag.enabled = true;
        drag.drag = 2f;

        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = m.particles;
        r.renderMode = ParticleSystemRenderMode.Mesh;
        r.mesh = Primitive(PrimitiveType.Sphere);
        return SavePrefab(go, "Dust_FX").GetComponent<ParticleSystem>();
    }

    // ------------------------------------------------------------------ environment

    // The queue winds round an oval island and ends, heading down, at the boarding gate.
    static readonly Vector3[] TrackKnots =
    {
        new Vector3(-7.8f, 0f, 8.0f), new Vector3(-5.7f, 0f, 8.0f), new Vector3(-4.7f, 0f, 9.1f),
        new Vector3(-4.7f, 0f, 11.6f), new Vector3(-3.6f, 0f, 12.75f), new Vector3(3.6f, 0f, 12.75f),
        new Vector3(4.7f, 0f, 11.6f), new Vector3(4.7f, 0f, 9.2f), new Vector3(3.7f, 0f, 8.1f),
        new Vector3(1.4f, 0f, 8.1f), new Vector3(0.25f, 0f, 7.5f), new Vector3(0f, 0f, 6.6f),
    };

    static GameObject BuildArena(Mats m, TMP_FontAsset font)
    {
        var root = new GameObject("Environment_Arena");
        var cube = Primitive(PrimitiveType.Cube);
        var cylinder = Primitive(PrimitiveType.Cylinder);
        var sphere = Primitive(PrimitiveType.Sphere);

        GameObject Block(string name, Mesh mesh, Material mat, Vector3 pos, Vector3 scale, bool shadows = false)
        {
            var r = MeshObject(name, root.transform, mesh, mat, shadows);
            r.transform.localPosition = pos;
            r.transform.localScale = scale;
            return r.gameObject;
        }

        // ground: pastel lot everywhere, slate strip for the bays, light plaza under the queue
        float lotMidZ = (Board.Top + Board.Bottom) / 2f;
        Block("LotFloor", cube, m.lot, new Vector3(0f, -0.05f, 0f), new Vector3(40f, 0.1f, 70f));
        Block("ParkingStrip", cube, m.strip, new Vector3(0f, 0.01f, 2.85f), new Vector3(40f, 0.02f, 6.2f));
        Block("StripCurbLow", cube, m.curb, new Vector3(0f, 0.03f, -0.25f), new Vector3(40f, 0.06f, 0.14f));
        Block("StripCurbHigh", cube, m.curb, new Vector3(0f, 0.03f, 5.95f), new Vector3(40f, 0.06f, 0.14f));
        Block("Plaza", cube, m.plaza, new Vector3(0f, 0.01f, 14.05f), new Vector3(40f, 0.02f, 16f));

        // subtle lot grid every two cells, a border, and dashes along the exit lane
        var lines = new List<IList<Vector2>>();
        for (int c = 0; c <= Board.Cols; c += 2) lines.Add(Rect2(Board.Left + c * Board.Cell, lotMidZ, 0.03f, Board.Rows * Board.Cell));
        for (int r = 0; r <= Board.Rows; r += 2) lines.Add(Rect2(0f, Board.Bottom + r * Board.Cell, Board.Cols * Board.Cell, 0.03f));
        MeshObject("LotGrid", root.transform, SaveMesh(FlatPolygons(lines, 0.004f), "Arena_LotGrid"), m.gridLine, false);
        var border = MeshObject("LotBorder", root.transform, SaveMesh(RoundedRectRing(Board.Cols * Board.Cell + 0.4f, Board.Rows * Board.Cell + 0.4f, 0.35f, 0.08f, 0.006f), "Arena_LotBorder"), m.gridLine, false);
        border.transform.localPosition = new Vector3(0f, 0f, lotMidZ);
        var dashes = new List<IList<Vector2>>();
        for (float x = -9f; x <= 9f; x += 1.3f)
            if (Mathf.Abs(x) > 1.1f) dashes.Add(Rect2(x, Board.ExitLaneZ, 0.6f, 0.08f));   // the gate chevrons sit in the middle
        MeshObject("LaneDashes", root.transform, SaveMesh(FlatPolygons(dashes, 0.025f), "Arena_LaneDashes"), m.marking, false);

        BuildBays(root.transform, m, font);
        BuildTrack(root.transform, m);

        // island and plaza greenery: toy palms and round bushes
        Block("Island", cylinder, m.grass, new Vector3(0f, 0.07f, 10.35f), new Vector3(6.2f, 0.07f, 1.9f));
        var (trunkMesh, frondMesh) = PalmMeshes();
        var bushMesh = Combine("Arena_Bush", new[]
        {
            Part(sphere, new Vector3(0f, 0.2f, 0f), Quaternion.identity, new Vector3(0.5f, 0.38f, 0.5f)),
            Part(sphere, new Vector3(0.22f, 0.15f, 0.08f), Quaternion.identity, Vector3.one * 0.34f),
            Part(sphere, new Vector3(-0.18f, 0.14f, -0.1f), Quaternion.identity, Vector3.one * 0.3f),
        });
        void Palm(Vector3 pos, float yaw, float scale)
        {
            var palm = new GameObject("Palm").transform;
            palm.SetParent(root.transform, false);
            palm.localPosition = pos;
            palm.localRotation = Quaternion.Euler(0f, yaw, 0f);
            palm.localScale = Vector3.one * scale;
            MeshObject("Trunk", palm, trunkMesh, m.trunk);
            MeshObject("Fronds", palm, frondMesh, m.leaf);
        }
        void Bush(Vector3 pos, float scale)
        {
            var bush = MeshObject("Bush", root.transform, bushMesh, m.leaf);
            bush.transform.localPosition = pos;
            bush.transform.localScale = Vector3.one * scale;
        }
        Palm(new Vector3(-2.1f, 0.12f, 10.4f), 20f, 0.9f);
        Palm(new Vector3(2.1f, 0.12f, 10.3f), 200f, 0.9f);
        Palm(new Vector3(-6.6f, 0f, 12.3f), 75f, 1f);
        Palm(new Vector3(6.6f, 0f, 12.3f), 250f, 1f);
        Bush(new Vector3(0f, 0.12f, 10.35f), 1.2f);
        foreach (float sx in new[] { -1f, 1f })
        {
            Bush(new Vector3(sx * 1.0f, 0.12f, 10.2f), 0.8f);
            Bush(new Vector3(sx * 2.85f, 0.12f, 10.35f), 0.7f);
            Bush(new Vector3(sx * 6.3f, 0f, 9.8f), 1f);
            Bush(new Vector3(sx * 6.0f, 0f, 6.35f), 0.8f);
        }

        // striped beach umbrellas between the gate and the shelters
        var canopy = SaveMesh(StripedCone(10, 0.62f, 0.92f, 1.17f), "Umbrella_Canopy");
        var pole = Combine("Umbrella_Pole", new[]
        {
            Part(cylinder, new Vector3(0f, 0.55f, 0f), Quaternion.identity, new Vector3(0.05f, 0.55f, 0.05f)),
            Part(sphere, new Vector3(0f, 1.2f, 0f), Quaternion.identity, Vector3.one * 0.08f),
        });
        foreach (float sx in new[] { -1f, 1f })
        {
            var umbrella = new GameObject("BeachUmbrella").transform;
            umbrella.SetParent(root.transform, false);
            umbrella.localPosition = new Vector3(sx * 2.75f, 0f, 6.6f);
            umbrella.localRotation = Quaternion.Euler(0f, sx * 18f, 0f);
            MeshObject("Pole", umbrella, pole, m.white);
            MeshObject("Canopy", umbrella, canopy, m.white).sharedMaterials = new[] { m.white, sx < 0f ? m.signBlue : m.coral };
        }

        // glowing chevrons on the strip lead from the gate down to the bays (z 5.3, not 5.5, so the curb doesn't cover the first)
        var chevronMesh = SaveMesh(FlatPolygons(ChevronShape(0.38f, 0.28f, 0.13f)), "Arena_Chevron");
        var chevrons = new GameObject("GateChevrons").transform;
        chevrons.SetParent(root.transform, false);
        chevrons.localPosition = new Vector3(0f, 0.02f, 5.3f);
        var pulse = chevrons.gameObject.AddComponent<ChevronPulse>();
        pulse.chevrons = new Renderer[3];
        for (int i = 0; i < 3; i++)
        {
            pulse.chevrons[i] = MeshObject($"Chevron_{i}", chevrons, chevronMesh, m.chevron, false);
            pulse.chevrons[i].transform.localPosition = new Vector3(0f, 0f, 0.3f - i * 0.3f);
        }

        BuildShelters(root.transform, m, font);

        // boarding gate: two posts and a yellow bar over the head of the queue
        var post = SaveMesh(RoundedBox(new Vector3(0.14f, 0.8f, 0.14f), 0.05f), "Arena_GatePost");
        var bar = SaveMesh(RoundedBox(new Vector3(2.6f, 0.14f, 0.14f), 0.06f), "Arena_GateBar");
        Block("GatePostL", post, m.white, new Vector3(-1.25f, 0.4f, 6.25f), Vector3.one, true);
        Block("GatePostR", post, m.white, new Vector3(1.25f, 0.4f, 6.25f), Vector3.one, true);
        Block("GateBar", bar, m.yellow, new Vector3(0f, 0.86f, 6.25f), Vector3.one, true);

        // bays and chevrons animate at runtime, so only the rest of the scenery is batched
        static bool Animated(Transform t)
        {
            for (; t != null; t = t.parent)
                if (t.name == "ParkingBays" || t.name == "GateChevrons") return true;
            return false;
        }
        foreach (Transform child in root.GetComponentsInChildren<Transform>())
            if (!Animated(child)) GameObjectUtility.SetStaticEditorFlags(child.gameObject, StaticEditorFlags.BatchingStatic);
        return SavePrefab(root, "Environment_Arena");
    }

    /// Palm trunk (stacked, leaning rings plus coconuts) and crown (drooping fronds), modelled at the origin.
    static (Mesh trunk, Mesh fronds) PalmMeshes()
    {
        var cylinder = Primitive(PrimitiveType.Cylinder);
        var sphere = Primitive(PrimitiveType.Sphere);
        var trunk = new List<CombineInstance>();
        Vector3 top = Vector3.zero;
        for (int k = 0; k < 6; k++)
        {
            float r = 0.11f - k * 0.008f;
            top = new Vector3(0.012f * k * k, 0.12f + k * 0.21f, 0f);
            trunk.Add(Part(cylinder, top, Quaternion.Euler(0f, 0f, -3f * k), new Vector3(2f * r, 0.115f, 2f * r)));
        }
        Vector3 crown = top + Vector3.up * 0.14f;
        foreach (float a in new[] { 0f, 120f, 240f })
            trunk.Add(Part(sphere, crown + Quaternion.Euler(0f, a, 0f) * new Vector3(0.08f, -0.07f, 0f), Quaternion.identity, Vector3.one * 0.11f));

        var leaf = RoundedBox(new Vector3(0.22f, 0.04f, 0.8f), 0.02f);
        var fronds = new List<CombineInstance> { Part(sphere, crown, Quaternion.identity, new Vector3(0.24f, 0.14f, 0.24f)) };
        for (int i = 0; i < 7; i++)
        {
            var q = Quaternion.Euler(0f, i * 360f / 7f, 0f) * Quaternion.Euler(24f, 0f, 0f);   // each frond droops outward
            fronds.Add(Part(leaf, crown + q * new Vector3(0f, 0f, 0.38f), q, Vector3.one));
        }
        return (Combine("Palm_Trunk", trunk), Combine("Palm_Fronds", fronds));
    }

    static void BuildBays(Transform parent, Mats m, TMP_FontAsset font)
    {
        var bays = new GameObject("ParkingBays").transform;
        bays.SetParent(parent, false);
        Vector2 size = Board.BaySize;
        var ring = SaveMesh(RoundedRectRing(size.x, size.y, 0.3f, 0.09f), "Bay_Outline");
        var glow = SaveMesh(RoundedRectRing(size.x + 0.36f, size.y + 0.36f, 0.45f, 0.14f), "Bay_Glow");
        var fill = SaveMesh(RoundedRectFill(size.x - 0.18f, size.y - 0.18f, 0.22f), "Bay_Fill");

        for (int i = 0; i < Board.BayCount; i++)
        {
            var bay = new GameObject($"Bay_{i}") { layer = SlotLayer };
            bay.transform.SetParent(bays, false);
            bay.transform.SetPositionAndRotation(Board.BayPosition(i), Board.BayRotation(i));
            var col = bay.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x, 0.3f, size.y);
            col.center = new Vector3(0f, 0.15f, 0f);

            MeshObject("Fill", bay.transform, fill, m.bayFill, false).transform.localPosition = Vector3.up * 0.022f;
            MeshObject("Outline", bay.transform, ring, m.marking, false).transform.localPosition = Vector3.up * 0.026f;
            // every bay gets a glow and a label so the slot data is complete; the slot manager hides what isn't in use
            var g = MeshObject("Glow", bay.transform, glow, m.marking, false);
            g.transform.localPosition = Vector3.up * 0.024f;
            var labelGo = new GameObject("Label");
            labelGo.transform.SetParent(bay.transform, false);
            labelGo.transform.localPosition = new Vector3(0f, 0.03f, 0f);
            labelGo.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            var label = labelGo.AddComponent<TextMeshPro>();
            label.font = font;
            label.text = i == 0 ? "VIP" : "+";
            label.fontSize = i == 0 ? 5.5f : 11f;
            label.fontStyle = FontStyles.Bold;
            label.color = i == 0 ? Hex("#F5B82E") : Hex("#7BE3BD");
            label.alignment = TextAlignmentOptions.Center;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.rectTransform.sizeDelta = new Vector2(1.4f, 1.4f);
        }
    }

    static void BuildTrack(Transform parent, Mats m)
    {
        var go = new GameObject("QueueTrack");
        go.transform.SetParent(parent, false);
        var container = go.AddComponent<SplineContainer>();
        container.Spline.Clear();
        foreach (var k in TrackKnots) container.Spline.Add(new BezierKnot(k), TangentMode.AutoSmooth);

        var pts = new List<Vector3>();
        const int samples = 320;
        for (int i = 0; i < samples; i++) pts.Add(container.EvaluatePosition(i / (samples - 1f)));

        var asphalt = new RibbonBuilder(pts);
        asphalt.Strip(-0.95f, 0.95f, 0.05f);
        MeshObject("Asphalt", go.transform, SaveMesh(asphalt.Build(), "Track_Asphalt"), m.track, false);

        var curbs = new RibbonBuilder(pts);
        curbs.Strip(0.95f, 1.17f, 0.11f);
        curbs.Strip(-1.17f, -0.95f, 0.11f);
        MeshObject("Curbs", go.transform, SaveMesh(curbs.Build(), "Track_Curbs"), m.curb);
    }

    static void BuildShelters(Transform parent, Mats m, TMP_FontAsset font)
    {
        var roof = Combine("Shelter_Roof", new[] { Part(RoundedBox(new Vector3(1.8f, 0.08f, 0.85f), 0.04f), new Vector3(0f, 0.95f, 0f)) });
        var glass = Combine("Shelter_Glass", new[] { Part(RoundedBox(new Vector3(1.6f, 0.62f, 0.04f), 0.02f), new Vector3(0f, 0.55f, 0.36f)) });
        var postMesh = RoundedBox(new Vector3(0.06f, 0.92f, 0.06f), 0.025f);
        var legMesh = RoundedBox(new Vector3(0.05f, 0.22f, 0.05f), 0.02f);
        var frame = Combine("Shelter_Frame", new[]
        {
            Part(postMesh, new Vector3(-0.82f, 0.46f, 0.36f)), Part(postMesh, new Vector3(0.82f, 0.46f, 0.36f)),
            Part(postMesh, new Vector3(-0.82f, 0.46f, -0.3f)), Part(postMesh, new Vector3(0.82f, 0.46f, -0.3f)),
            Part(legMesh, new Vector3(-0.4f, 0.11f, 0.15f)), Part(legMesh, new Vector3(0.4f, 0.11f, 0.15f)),
            Part(RoundedBox(new Vector3(0.05f, 1.1f, 0.05f), 0.02f), new Vector3(1.05f, 0.55f, -0.3f)),   // sign post
        });
        var bench = Combine("Shelter_Bench", new[] { Part(RoundedBox(new Vector3(1.0f, 0.07f, 0.28f), 0.03f), new Vector3(0f, 0.25f, 0.15f)) });
        var sign = Combine("Shelter_Sign", new[] { Part(RoundedBox(new Vector3(0.36f, 0.36f, 0.05f), 0.08f), new Vector3(1.05f, 1.15f, -0.3f)) });

        foreach (float side in new[] { -1f, 1f })
        {
            var shelter = new GameObject(side < 0 ? "BusShelterL" : "BusShelterR").transform;
            shelter.SetParent(parent, false);
            shelter.localPosition = new Vector3(side * 4.6f, 0f, 6.5f);
            shelter.localRotation = Quaternion.Euler(0f, 180f, 0f);   // open side faces the bays
            MeshObject("Roof", shelter, roof, m.roofGlass);
            MeshObject("Glass", shelter, glass, m.roofGlass);
            MeshObject("Frame", shelter, frame, m.white);
            MeshObject("Bench", shelter, bench, m.wood);
            MeshObject("Sign", shelter, sign, m.signBlue);

            var label = new GameObject("RouteText").AddComponent<TextMeshPro>();
            label.transform.SetParent(shelter, false);
            label.transform.localPosition = new Vector3(1.05f, 1.15f, -0.33f);
            label.transform.localRotation = Quaternion.identity;
            label.font = font;
            label.text = "BUS";
            label.fontSize = 1.4f;
            label.fontStyle = FontStyles.Bold;
            label.alignment = TextAlignmentOptions.Center;
            label.color = Color.white;
            label.rectTransform.sizeDelta = new Vector2(0.4f, 0.3f);
        }
    }

    // ------------------------------------------------------------------ levels

    /// Generates levels 1..30 with the runtime generator, re-checks each with the headless solver and saves them
    /// to Resources/Levels; later levels are generated in game from the same seeds.
    static void BakeLevels()
    {
        for (int n = 1; n <= BakedLevelCount; n++)
        {
            var level = ProceduralLevelGenerator.GenerateLevel(n);
            if (!ProceduralLevelGenerator.VerifyLevelSolvable(level)) throw new Exception($"[BusJam] Level {n} failed the solvability check");
            int colors = level.vehicles.Select(v => v.color).Distinct().Count();
            int buses = level.vehicles.Count(v => v.type == VehicleType.Bus);
            SaveAsset(level, $"{LevelDir}/Level_{n:00}.asset");
            Debug.Log($"[BusJam] Level {n}: {level.vehicles.Count} vehicles ({buses} buses), {colors} colors, {level.passengers.Count} passengers, solvable");
        }
    }

    static T SaveAsset<T>(T fresh, string path) where T : Object
    {
        fresh.name = Path.GetFileNameWithoutExtension(path);
        var existing = AssetDatabase.LoadAssetAtPath<T>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(fresh, path);
            return fresh;
        }
        EditorUtility.CopySerialized(fresh, existing);
        Object.DestroyImmediate(fresh);
        EditorUtility.SetDirty(existing);
        return existing;
    }

    // ------------------------------------------------------------------ UI sprites

    class Sprites
    {
        public Sprite rounded, circle, star, restart, pause, crown, sort, shuffle;
    }

    static Sprites CreateSprites()
    {
        var s = new Sprites();
        var c128 = new Vector2(64f, 64f);
        var c256 = new Vector2(128f, 128f);

        s.rounded = Paint("RoundedRect", 128, p => White(SdRoundBox(p - c128, new Vector2(63f, 63f), 44f)), new Vector4(48, 48, 48, 48));
        s.circle = Paint("Circle", 128, p => White((p - c128).magnitude - 62f));
        s.star = Paint("Star", 256, p => White(SdPolygon(StarPoints(c256, 120f, 54f), p)));

        s.pause = Paint("Icon_Pause", 128, p => White(Mathf.Min(
            SdRoundBox(p - new Vector2(46f, 64f), new Vector2(12f, 40f), 6f),
            SdRoundBox(p - new Vector2(82f, 64f), new Vector2(12f, 40f), 6f))));

        s.restart = Paint("Icon_Restart", 128, p =>
        {
            Vector2 q = p - c128;
            const float radius = 36f, width = 13f, gapFrom = 40f, gapTo = 110f;
            float ang = Mathf.Atan2(q.y, q.x) * Mathf.Rad2Deg;
            float ring = ang > gapFrom && ang < gapTo ? 999f : Mathf.Abs(q.magnitude - radius) - width / 2f;
            Vector2 radial = Dir(gapFrom), tangent = new Vector2(-radial.y, radial.x);
            Vector2 at = c128 + radial * radius;
            var head = new[] { at + radial * 18f - tangent * 3f, at + tangent * 20f, at - radial * 18f - tangent * 3f };
            return White(Mathf.Min(ring, SdPolygon(head, p)));
        });

        var gold = Hex("#FFC93C");
        var goldEdge = Hex("#B86E00");
        var crownBody = new[]
        {
            new Vector2(52f, 96f), new Vector2(40f, 186f), new Vector2(90f, 140f), new Vector2(128f, 206f),
            new Vector2(166f, 140f), new Vector2(216f, 186f), new Vector2(204f, 96f),
        };
        Vector2[] peaks = { new Vector2(40f, 190f), new Vector2(128f, 210f), new Vector2(216f, 190f) };
        s.crown = Paint("Icon_VIP", 256, p =>
        {
            float shape = Mathf.Min(SdPolygon(crownBody, p), SdRoundBox(p - new Vector2(128f, 88f), new Vector2(84f, 20f), 8f));
            foreach (var k in peaks) shape = Mathf.Min(shape, (p - k).magnitude - 15f);
            var c = Over(Color.clear, goldEdge, Cover(shape - 9f));
            c = Over(c, gold, Cover(shape));
            c = Over(c, Hex("#FFE58A"), Cover(SdRoundBox(p - new Vector2(128f, 150f), new Vector2(40f, 14f), 7f) + 0f) * 0.6f);
            c = Over(c, Hex("#F23838"), Cover((p - new Vector2(128f, 88f)).magnitude - 13f));
            return c;
        });

        Color[] barColors = { ColorPalette.Get(VehicleColor.Blue), ColorPalette.Get(VehicleColor.Yellow), ColorPalette.Get(VehicleColor.Pink) };
        float[] barLength = { 170f, 128f, 86f };
        s.sort = Paint("Icon_Sort", 256, p =>
        {
            var c = Color.clear;
            for (int i = 0; i < 3; i++)
            {
                float y = 186f - i * 56f, len = barLength[i];
                float d = SdRoundBox(p - new Vector2(40f + len / 2f, y), new Vector2(len / 2f, 20f), 20f);
                c = Over(c, Navy, Cover(d - 8f));
                c = Over(c, barColors[i], Cover(d));
            }
            return c;
        });

        s.shuffle = Paint("Icon_Shuffle", 256, p =>
        {
            var c = Color.clear;
            c = ArrowLayer(c, p, new Vector2(46f, 70f), new Vector2(210f, 196f), ColorPalette.Get(VehicleColor.Orange));
            c = ArrowLayer(c, p, new Vector2(46f, 196f), new Vector2(210f, 70f), ColorPalette.Get(VehicleColor.Purple));
            return c;
        });
        return s;
    }

    static Color ArrowLayer(Color c, Vector2 p, Vector2 from, Vector2 to, Color color)
    {
        Vector2 dir = (to - from).normalized, perp = new Vector2(-dir.y, dir.x);
        Vector2 baseCenter = to - dir * 50f;
        float shaft = SdSegment(p, from, baseCenter, 14f);
        float head = SdPolygon(new[] { baseCenter + perp * 34f, to, baseCenter - perp * 34f }, p);
        float d = Mathf.Min(shaft, head);
        c = Over(c, Navy, Cover(d - 8f));
        return Over(c, color, Cover(d));
    }

    static Sprite Paint(string name, int size, Func<Vector2, Color> shade, Vector4 border = default)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
            pixels[y * size + x] = shade(new Vector2(x + 0.5f, y + 0.5f));
        tex.SetPixels(pixels);
        string path = $"{SpriteDir}/{name}.png";
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);

        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.mipmapEnabled = false;
        importer.alphaIsTransparency = true;
        importer.spriteBorder = border;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    static float Cover(float d) => Mathf.Clamp01(0.5f - d);            // signed distance in pixels → antialiased coverage

    static Color White(float d) => new Color(1f, 1f, 1f, Cover(d));

    static Color Over(Color dst, Color src, float coverage)
    {
        float a = src.a * coverage;
        float outA = a + dst.a * (1f - a);
        if (outA <= 0f) return Color.clear;
        Color rgb = (src * a + dst * dst.a * (1f - a)) / outA;
        rgb.a = outA;
        return rgb;
    }

    static Vector2 Dir(float degrees) => new Vector2(Mathf.Cos(degrees * Mathf.Deg2Rad), Mathf.Sin(degrees * Mathf.Deg2Rad));

    static float SdRoundBox(Vector2 p, Vector2 half, float r)
    {
        Vector2 q = new Vector2(Mathf.Abs(p.x), Mathf.Abs(p.y)) - half + Vector2.one * r;
        return Vector2.Max(q, Vector2.zero).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
    }

    static float SdSegment(Vector2 p, Vector2 a, Vector2 b, float r)
    {
        Vector2 pa = p - a, ba = b - a;
        float h = Mathf.Clamp01(Vector2.Dot(pa, ba) / Vector2.Dot(ba, ba));
        return (pa - ba * h).magnitude - r;
    }

    /// Signed distance to any simple polygon (negative inside).
    static float SdPolygon(IList<Vector2> v, Vector2 p)
    {
        float d = Vector2.Dot(p - v[0], p - v[0]);
        float s = 1f;
        for (int i = 0, j = v.Count - 1; i < v.Count; j = i, i++)
        {
            Vector2 e = v[j] - v[i], w = p - v[i];
            Vector2 b = w - e * Mathf.Clamp01(Vector2.Dot(w, e) / Vector2.Dot(e, e));
            d = Mathf.Min(d, Vector2.Dot(b, b));
            bool c1 = p.y >= v[i].y, c2 = p.y < v[j].y, c3 = e.x * w.y > e.y * w.x;
            if ((c1 && c2 && c3) || (!c1 && !c2 && !c3)) s = -s;
        }
        return s * Mathf.Sqrt(d);
    }

    static Vector2[] StarPoints(Vector2 c, float outer, float inner)
    {
        var pts = new Vector2[10];
        for (int i = 0; i < 10; i++) pts[i] = c + Dir(90f + i * 36f) * (i % 2 == 0 ? outer : inner);
        return pts;
    }

    // ------------------------------------------------------------------ scene & HUD

    static void BuildScene(GameObject arenaPrefab, StickmanAnimator stickman, VehicleController car, VehicleController van, VehicleController bus,
        ParticleSystem confetti, ParticleSystem impact, ParticleSystem dust, Sprites sprites, TMP_FontAsset font, Material outlineFont)
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = Ambient;
        RenderSettings.skybox = null;
        RenderSettings.fog = false;

        var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Hex("#DCE3F2");
        cam.fieldOfView = 28f;
        cam.nearClipPlane = 1f;
        cam.farClipPlane = 300f;
        camGo.AddComponent<AudioListener>();
        camGo.AddComponent<UniversalAdditionalCameraData>();
        camGo.transform.SetPositionAndRotation(new Vector3(0f, 38f, -13.5f), Quaternion.Euler(68f, 0f, 0f));

        var sunGo = new GameObject("Directional Light");
        var sun = sunGo.AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = SunColor;
        sun.intensity = SunIntensity;
        sun.shadows = LightShadows.Soft;
        sun.shadowStrength = 0.35f;
        sun.shadowBias = 0.05f;
        sun.shadowNormalBias = 0.4f;
        sunGo.transform.rotation = Quaternion.Euler(SunEuler);
        sunGo.AddComponent<UniversalAdditionalLightData>().usePipelineSettings = false;   // use this light's own bias values

        var arena = (GameObject)PrefabUtility.InstantiatePrefab(arenaPrefab);

        var slotManager = new GameObject("ParkingSlots").AddComponent<ParkingSlotManager>();
        for (int i = 0; i < Board.BayCount; i++)
        {
            var bay = arena.transform.Find($"ParkingBays/Bay_{i}");
            slotManager.slots.Add(new ParkingSlotManager.Slot
            {
                kind = i == 0 ? ParkingSlotManager.Kind.Vip : i >= 5 ? ParkingSlotManager.Kind.Extra : ParkingSlotManager.Kind.Standard,
                root = bay,
                outline = bay.Find("Outline").GetComponent<Renderer>(),
                fill = bay.Find("Fill").GetComponent<Renderer>(),
                glow = bay.Find("Glow")?.GetComponent<Renderer>(),
                label = bay.Find("Label")?.GetComponent<TextMeshPro>(),
                tapCollider = bay.GetComponent<Collider>(),
            });
        }

        var queue = new GameObject("PassengerQueue").AddComponent<PassengerQueueManager>();
        queue.path = arena.GetComponentInChildren<SplineContainer>();
        queue.stickmanPrefab = stickman;

        var loader = new GameObject("LevelLoader").AddComponent<LevelLoader>();
        loader.carPrefab = car;
        loader.vanPrefab = van;
        loader.busPrefab = bus;

        var hud = BuildHud(sprites, font, outlineFont);
        new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

        var soundGo = new GameObject("SoundManager");
        var audio = soundGo.AddComponent<AudioSource>();
        audio.playOnAwake = false;
        audio.spatialBlend = 0f;
        soundGo.AddComponent<SoundManager>().source = audio;

        var gm = new GameObject("GameManager").AddComponent<GameManager>();
        gm.loader = loader;
        gm.slots = slotManager;
        gm.queue = queue;
        gm.hud = hud;
        gm.cam = cam;
        gm.confettiPrefab = confetti;
        gm.impactPrefab = impact;
        gm.dustPrefab = dust;

        EditorSceneManager.SaveScene(scene, ScenePath);
    }

    static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    static void Place(RectTransform rt, Vector2 anchor, Vector2 pos, Vector2 size)
    {
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
    }

    static void Stretch(RectTransform rt, float left = 0f, float bottom = 0f, float right = 0f, float top = 0f)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(left, bottom);
        rt.offsetMax = new Vector2(-right, -top);
    }

    /// cornerScale > 1 shrinks the 9-slice corners, < 1 enlarges them.
    static Image NewImage(string name, Transform parent, Sprite sprite, Color color, float cornerScale = 1f)
    {
        var img = NewRect(name, parent).gameObject.AddComponent<Image>();
        img.sprite = sprite;
        img.color = color;
        img.raycastTarget = false;
        if (sprite != null && sprite.border != Vector4.zero)
        {
            img.type = Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = cornerScale;
        }
        return img;
    }

    static TextMeshProUGUI NewText(string name, Transform parent, string text, float size, Color color, TMP_FontAsset font, Material mat)
    {
        var t = NewRect(name, parent).gameObject.AddComponent<TextMeshProUGUI>();
        t.font = font;
        if (mat != null) t.fontSharedMaterial = mat;
        t.text = text;
        t.fontSize = size;
        t.color = color;
        t.fontStyle = FontStyles.Bold;
        t.alignment = TextAlignmentOptions.Center;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.raycastTarget = false;
        return t;
    }

    /// Rounded face over a darker bottom lip, with a soft gloss band.
    static Button GlossyButton(string name, Transform parent, Vector2 size, Color face, Color lip, Sprite rounded, float cornerScale)
    {
        var lipImage = NewImage(name, parent, rounded, lip, cornerScale);
        lipImage.raycastTarget = true;
        lipImage.rectTransform.sizeDelta = size;
        var faceImage = NewImage("Face", lipImage.transform, rounded, face, cornerScale);
        Stretch(faceImage.rectTransform, 0f, 10f, 0f, 0f);
        var gloss = NewImage("Gloss", faceImage.transform, rounded, new Color(1f, 1f, 1f, 0.25f), cornerScale * 1.6f);
        gloss.rectTransform.anchorMin = new Vector2(0f, 0.52f);
        gloss.rectTransform.anchorMax = Vector2.one;
        gloss.rectTransform.offsetMin = new Vector2(10f, 0f);
        gloss.rectTransform.offsetMax = new Vector2(-10f, -7f);
        var button = lipImage.gameObject.AddComponent<Button>();
        button.targetGraphic = faceImage;
        return button;
    }

    static Button TextButton(string name, Transform parent, string label, Vector2 pos, Vector2 size, Color face, Color lip, Sprites s, TMP_FontAsset font, Material outlineFont, out TextMeshProUGUI text)
    {
        var b = GlossyButton(name, parent, size, face, lip, s.rounded, 1.2f);
        Place((RectTransform)b.transform, new Vector2(0.5f, 0.5f), pos, size);
        text = NewText("Label", b.transform.Find("Face"), label, 50f, Color.white, font, outlineFont);
        Stretch(text.rectTransform);
        return b;
    }

    static GameObject Popup(string name, Transform root, Vector2 cardSize, Sprites s, out RectTransform card)
    {
        var dim = NewImage(name, root, null, new Color(0.07f, 0.09f, 0.15f, 0.62f));
        dim.raycastTarget = true;                       // swallows taps meant for the board
        Stretch(dim.rectTransform);
        var cardImage = NewImage("Card", dim.transform, s.rounded, Color.white, 0.8f);
        card = cardImage.rectTransform;
        Place(card, new Vector2(0.5f, 0.5f), Vector2.zero, cardSize);
        return dim.gameObject;
    }

    static GameHUDController BuildHud(Sprites s, TMP_FontAsset font, Material outlineFont)
    {
        var canvasGo = new GameObject("HUD Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvasGo.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1080f, 1920f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        var hud = canvasGo.AddComponent<GameHUDController>();
        var root = canvasGo.transform;

        Color sky = Hex("#2EA8FF"), skyLip = Hex("#1B75D1");
        Color green = Hex("#3DCB5A"), greenLip = Hex("#25984A");
        Color orange = Hex("#FF9F1C"), orangeLip = Hex("#D9770B");

        // top bar
        Button IconButton(string name, Vector2 anchor, Vector2 pos, Sprite icon)
        {
            var b = GlossyButton(name, root, new Vector2(105f, 105f), sky, skyLip, s.rounded, 1.8f);
            Place((RectTransform)b.transform, anchor, pos, new Vector2(105f, 105f));
            var img = NewImage("Icon", b.transform.Find("Face"), icon, Color.white);
            Place(img.rectTransform, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(70f, 70f));
            return b;
        }
        hud.restartButton = IconButton("RestartButton", new Vector2(0f, 1f), new Vector2(95f, -110f), s.restart);
        hud.pauseButton = IconButton("PauseButton", new Vector2(1f, 1f), new Vector2(-95f, -110f), s.pause);

        hud.levelText = NewText("LevelTitle", root, "Level 1", 56f, Color.white, font, outlineFont);
        Place(hud.levelText.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -110f), new Vector2(600f, 90f));

        var pill = NewImage("CoinPill", root, s.rounded, new Color(0.12f, 0.14f, 0.2f, 0.35f), 2.2f);
        Place(pill.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -186f), new Vector2(190f, 56f));
        var coin = NewImage("Coin", pill.transform, s.circle, Hex("#FFC93C"));
        Place(coin.rectTransform, new Vector2(0f, 0.5f), new Vector2(30f, 0f), new Vector2(40f, 40f));
        hud.coinText = NewText("Coins", pill.transform, "0", 36f, Color.white, font, outlineFont);
        Stretch(hud.coinText.rectTransform, 52f, 0f, 10f, 0f);

        // booster bar
        var bar = NewRect("BoosterBar", root);
        Place(bar, new Vector2(0.5f, 0f), new Vector2(0f, 135f), new Vector2(295f * 3f + 64f, 165f));
        var layout = bar.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 32f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = layout.childControlHeight = false;
        layout.childForceExpandWidth = layout.childForceExpandHeight = false;
        hud.boosterBar = bar;

        GameHUDController.BoosterCard Card(string label, Sprite icon)
        {
            var holder = NewRect(label, bar);
            holder.sizeDelta = new Vector2(295f, 165f);
            var highlight = NewImage("Highlight", holder, s.rounded, new Color(1f, 0.8f, 0.2f, 1f), 1.2f);
            Stretch(highlight.rectTransform, -12f, -12f, -12f, -12f);
            var b = GlossyButton("Button", holder, new Vector2(295f, 165f), Hex("#F4F8FF"), Hex("#2596FF"), s.rounded, 1.5f);
            Stretch((RectTransform)b.transform);
            var face = (RectTransform)b.transform.Find("Face");
            Stretch(face, 7f, 44f, 7f, 7f);                // leaves a blue base for the label
            Object.DestroyImmediate(face.Find("Gloss").gameObject);
            var iconImage = NewImage("Icon", face, icon, Color.white);
            iconImage.preserveAspect = true;
            Place(iconImage.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, 4f), new Vector2(100f, 100f));
            var text = NewText("Label", b.transform, label, 40f, Color.white, font, outlineFont);
            Place(text.rectTransform, new Vector2(0.5f, 0f), new Vector2(0f, 28f), new Vector2(280f, 56f));
            var badge = NewImage("Badge", b.transform, s.circle, orange);
            Place(badge.rectTransform, new Vector2(1f, 1f), new Vector2(-6f, -6f), new Vector2(66f, 66f));
            var count = NewText("Count", badge.transform, "1", 38f, Color.white, font, outlineFont);
            Stretch(count.rectTransform);
            return new GameHUDController.BoosterCard { button = b, badge = badge, badgeText = count, highlight = highlight };
        }
        hud.vipCard = Card("VIP", s.crown);
        hud.sortCard = Card("Sort", s.sort);
        hud.shuffleCard = Card("Shuffle", s.shuffle);

        hud.toastText = NewText("Toast", root, "", 46f, Color.white, font, outlineFont);
        Place(hud.toastText.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, 420f), new Vector2(1000f, 80f));

        // victory
        hud.victoryPanel = Popup("VictoryPanel", root, new Vector2(840f, 960f), s, out var victoryCard);
        hud.victoryTitle = NewText("Title", victoryCard, "Level 1 Complete!", 64f, Navy, font, null);
        Place(hud.victoryTitle.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -110f), new Vector2(800f, 100f));
        hud.stars = new Image[3];
        for (int i = 0; i < 3; i++)
        {
            hud.stars[i] = NewImage($"Star{i}", victoryCard, s.star, Hex("#FFC93C"));
            Place(hud.stars[i].rectTransform, new Vector2(0.5f, 0.5f), new Vector2((i - 1) * 200f, i == 1 ? 150f : 110f), Vector2.one * (i == 1 ? 210f : 170f));
        }
        hud.victoryReward = NewText("Reward", victoryCard, "+50 coins", 54f, Hex("#FFC93C"), font, outlineFont);
        Place(hud.victoryReward.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, -60f), new Vector2(700f, 80f));
        hud.nextButton = TextButton("NextButton", victoryCard, "Next Level", new Vector2(0f, -280f), new Vector2(520f, 150f), green, greenLip, s, font, outlineFont, out _);

        // out of space
        hud.losePanel = Popup("LosePanel", root, new Vector2(840f, 860f), s, out var loseCard);
        var loseTitle = NewText("Title", loseCard, "Out of Parking Space!", 58f, Navy, font, null);
        Place(loseTitle.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -120f), new Vector2(800f, 100f));
        var loseText = NewText("Subtitle", loseCard, "Every bay is taken.", 40f, Hex("#6B7490"), font, null);
        loseText.fontStyle = FontStyles.Normal;
        Place(loseText.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -210f), new Vector2(800f, 70f));
        hud.reviveButton = TextButton("ReviveButton", loseCard, "Revive (Unlock Slot)", new Vector2(0f, -40f), new Vector2(660f, 150f), green, greenLip, s, font, outlineFont, out var reviveLabel);
        reviveLabel.fontSize = 46f;
        hud.retryButton = TextButton("RetryButton", loseCard, "Try Again", new Vector2(0f, -230f), new Vector2(660f, 150f), sky, skyLip, s, font, outlineFont, out _);

        // pause
        hud.pausePanel = Popup("PausePanel", root, new Vector2(760f, 1070f), s, out var pauseCard);
        var pauseTitle = NewText("Title", pauseCard, "Paused", 72f, Navy, font, null);
        Place(pauseTitle.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -110f), new Vector2(700f, 100f));
        hud.resumeButton = TextButton("ResumeButton", pauseCard, "Resume", new Vector2(0f, 175f), new Vector2(560f, 140f), green, greenLip, s, font, outlineFont, out _);
        hud.pauseRestartButton = TextButton("RestartButton", pauseCard, "Restart Level", new Vector2(0f, 5f), new Vector2(560f, 140f), sky, skyLip, s, font, outlineFont, out _);
        hud.soundButton = TextButton("SoundButton", pauseCard, "Sound: On", new Vector2(0f, -165f), new Vector2(560f, 140f), orange, orangeLip, s, font, outlineFont, out var soundLabel);
        hud.soundLabel = soundLabel;
        hud.hapticsButton = TextButton("HapticsButton", pauseCard, "Haptics: On", new Vector2(0f, -335f), new Vector2(560f, 140f), Hex("#A066F0"), Hex("#7443C4"), s, font, outlineFont, out var hapticsLabel);
        hud.hapticsLabel = hapticsLabel;

        return hud;
    }

    // ------------------------------------------------------------------ wiring check

    /// Fails the build if any serialized reference on this project's components, in the scene or in the given
    /// prefabs, was left empty (prefab links, AudioSource, seat counters, HUD buttons and labels, bay parts).
    static void ValidateWiring(params string[] prefabNames)
    {
        var problems = new List<string>();
        int checkedCount = 0;
        void Check(MonoBehaviour mb, string where)
        {
            if (mb == null || mb.GetType().Assembly != typeof(GameManager).Assembly) return;
            checkedCount++;
            var it = new SerializedObject(mb).GetIterator();
            while (it.NextVisible(true))
                if (it.propertyType == SerializedPropertyType.ObjectReference && it.objectReferenceValue == null)
                    problems.Add($"{where} > {mb.GetType().Name}.{it.propertyPath}");
        }
        foreach (var mb in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include))
            Check(mb, mb.gameObject.scene.name + "/" + mb.gameObject.name);
        foreach (var name in prefabNames)   // loaded by path: opening the new scene unloads earlier prefab handles
            foreach (var mb in AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/{name}.prefab").GetComponentsInChildren<MonoBehaviour>(true))
                Check(mb, name + "/" + mb.gameObject.name);

        if (problems.Count > 0) throw new Exception("[BusJam] Unwired references:\n" + string.Join("\n", problems));
        Debug.Log($"[BusJam] Wiring check passed: {checkedCount} components, no empty references");
    }
}
