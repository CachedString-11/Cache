using System.Runtime.InteropServices;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Color = Microsoft.Xna.Framework.Color;
using Keys = Microsoft.Xna.Framework.Input.Keys;
using ButtonState = Microsoft.Xna.Framework.Input.ButtonState;
using Rectangle = Microsoft.Xna.Framework.Rectangle;

namespace HyperCraft;

internal static class Program
{
    private static void Main(string[] args)
    {
        HyperCraftGame.SmokeTest = args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase);
        int sceneArgument = Array.FindIndex(args, a => a.Equals("--scene", StringComparison.OrdinalIgnoreCase));
        if (sceneArgument >= 0 && sceneArgument + 1 < args.Length)
            HyperCraftGame.InitialScene = args[sceneArgument + 1];
        try
        {
            using var game = new HyperCraftGame();
            game.Run();
        }
        catch (Exception ex)
        {
            string output = Environment.GetEnvironmentVariable("HYPERCRAFT_TEST_OUTPUT") ?? Environment.CurrentDirectory;
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "HyperCraft-runtime.txt"), "FATAL:\n" + ex);
            Environment.ExitCode = 1;
        }
    }
}

internal sealed class HyperCraftGame : Game
{
    public static bool SmokeTest { get; set; }
    public static string InitialScene { get; set; } = "sunset";

    private readonly record struct LightingProfile(
        string Name, Vector3 SunUp, Color SkyTop, Color SkyMid, Color SkyHorizon, Color Fog,
        Color CloudTint, Color OrbColor, Color GlowColor, Vector3 AmbientTint,
        Vector3 SunColor, float SunIntensity, float OrbX, float OrbY, bool ShowOrb, bool ShowStars);

    private static readonly LightingProfile[] LightingProfiles =
    [
        new("sunrise", Vector3.Normalize(new Vector3(-.62f, .20f, -.76f)),
            new Color(43, 52, 100), new Color(137, 91, 132), new Color(255, 183, 139), new Color(190, 126, 124),
            new Color(255, 170, 143, 185), new Color(255, 226, 190), new Color(255, 137, 103),
            new Vector3(1.02f, .79f, .73f), new Vector3(1.0f, .55f, .34f), .68f, .47f, .115f, true, false),
        new("sunset", Vector3.Normalize(new Vector3(.62f, .16f, .77f)),
            new Color(42, 37, 82), new Color(137, 65, 119), new Color(255, 132, 91), new Color(190, 105, 105),
            new Color(255, 135, 124, 192), new Color(255, 211, 147), new Color(255, 93, 57),
            new Vector3(1.14f, .84f, .72f), new Vector3(1.0f, .49f, .28f), .90f, .62f, .115f, true, false),
        new("day", Vector3.Normalize(new Vector3(.38f, .88f, .28f)),
            new Color(43, 102, 169), new Color(112, 171, 207), new Color(207, 229, 239), new Color(119, 166, 194),
            new Color(255, 255, 255, 128), new Color(255, 246, 221), new Color(255, 219, 164),
            new Vector3(1.0f, 1.0f, 1.0f), new Vector3(1.0f, .94f, .82f), 1.05f, .54f, .13f, true, false),
        new("night", Vector3.Normalize(new Vector3(-.18f, .96f, .22f)),
            new Color(5, 9, 25), new Color(17, 27, 55), new Color(48, 64, 103), new Color(18, 27, 51),
            new Color(127, 150, 196, 92), new Color(214, 228, 255), new Color(93, 132, 205),
            new Vector3(.63f, .73f, 1.04f), new Vector3(.40f, .52f, .92f), 0f, .58f, .16f, true, true)
    ];

    private int lightingIndex = 1;
    private LightingProfile Lighting => LightingProfiles[lightingIndex];

    private const int WorldSize = 160;
    private const int WorldHeight = 56;
    private const int WaterLevel = 14;
    private readonly GraphicsDeviceManager graphics;
    private readonly byte[,,] blocks = new byte[WorldSize, WorldHeight, WorldSize];
    private readonly int[,] heights = new int[WorldSize, WorldSize];
    private readonly float[,] sunlight = new float[WorldSize, WorldSize];
    private const int AtlasTileSize = 16;
    private const int AtlasColumns = 21;
    private const int ChunkSize = 16;
    private const int ShadowMapSize = 2048;
    private readonly Dictionary<int, ChunkMesh> terrainChunks = new();
    private readonly List<TerrainVertex> waterVertices = new(12_000);

    private SpriteBatch? spriteBatch;
    private Texture2D? pixel;
    private Texture2D? blockAtlas;
    private Texture2D? cloudTexture;
    private RenderTarget2D? shadowTarget;
    private Effect? worldEffect;
    private VertexBuffer? waterBuffer;
    private int terrainPrimitiveCount;
    private int waterPrimitiveCount;

    private Vector3 camera = new(WorldSize * .57f, 38f, WorldSize - 22f);
    private float yaw = -90f;
    private float pitch = -24f;
    private float elapsed;
    private int selectedBlock = 1;
    private bool mouseCaptured = true;
    private bool showHud = true;
    private bool screenshotTaken;
    private bool worldDirty = true;
    private bool walkingMode;
    private float verticalVelocity;
    private string statusMessage = string.Empty;
    private float statusMessageTimer;
    private KeyboardState previousKeyboard;
    private MouseState previousMouse;
    private int mouseCenterX = 640;
    private int mouseCenterY = 360;

    private static readonly int[] TriangleOrder = [0, 1, 2, 0, 2, 3];

    private readonly record struct FaceDefinition(
        int Dx, int Dy, int Dz, Vector3 Normal, Vector3[] Corners);

    private static readonly FaceDefinition[] Faces =
    [
        new( 1, 0, 0, Vector3.UnitX,  [new(1,0,0), new(1,1,0), new(1,1,1), new(1,0,1)]),
        new(-1, 0, 0,-Vector3.UnitX,  [new(0,0,1), new(0,1,1), new(0,1,0), new(0,0,0)]),
        new( 0, 1, 0, Vector3.UnitY,  [new(0,1,1), new(1,1,1), new(1,1,0), new(0,1,0)]),
        new( 0,-1, 0,-Vector3.UnitY,  [new(0,0,0), new(1,0,0), new(1,0,1), new(0,0,1)]),
        new( 0, 0, 1, Vector3.UnitZ,  [new(1,0,1), new(1,1,1), new(0,1,1), new(0,0,1)]),
        new( 0, 0,-1,-Vector3.UnitZ,  [new(0,0,0), new(0,1,0), new(1,1,0), new(1,0,0)])
    ];

    public HyperCraftGame()
    {
        lightingIndex = Array.FindIndex(LightingProfiles,
            p => p.Name.Equals(InitialScene, StringComparison.OrdinalIgnoreCase));
        if (lightingIndex < 0)
            lightingIndex = 1;

        graphics = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth = SmokeTest ? 1280 : 1440,
            PreferredBackBufferHeight = SmokeTest ? 720 : 900,
            SynchronizeWithVerticalRetrace = true,
            PreferMultiSampling = false,
            GraphicsProfile = GraphicsProfile.HiDef
        };
        Content.RootDirectory = "Content";
        IsMouseVisible = SmokeTest;
        showHud = !SmokeTest;
        IsFixedTimeStep = false;
        Window.Title = "HyperCraft";
    }

    protected override void Initialize()
    {
        Window.Title = "HyperCraft";
        Window.AllowUserResizing = !SmokeTest;
        base.Initialize();
        mouseCenterX = Math.Max(1, Window.ClientBounds.Width / 2);
        mouseCenterY = Math.Max(1, Window.ClientBounds.Height / 2);
        if (!SmokeTest && mouseCaptured)
            Mouse.SetPosition(mouseCenterX, mouseCenterY);
    }

    protected override void LoadContent()
    {
        using Stream? effectStream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("HyperCraft.Assets.World.mgfxo");
        if (effectStream == null)
            throw new FileNotFoundException("Embedded HLSL effect is missing. Compile Assets/World.fx with MGFXC before building.");
        using var effectBytes = new MemoryStream();
        effectStream.CopyTo(effectBytes);
        worldEffect = new Effect(GraphicsDevice, effectBytes.ToArray());
        spriteBatch = new SpriteBatch(GraphicsDevice);
        pixel = new Texture2D(GraphicsDevice, 1, 1);
        pixel.SetData([Color.White]);
        blockAtlas = CreateBlockAtlas();
        cloudTexture = CreateCloudTexture();
        shadowTarget = new RenderTarget2D(
            GraphicsDevice, ShadowMapSize, ShadowMapSize, false,
            SurfaceFormat.Single, DepthFormat.Depth24);

        BuildWorld();
        if (TryLoadWorld())
        {
            statusMessage = "WORLD LOADED";
            statusMessageTimer = 3f;
        }
        BuildSunlightMap();
        RebuildMeshes();
    }

    private Texture2D CreateBlockAtlas()
    {
        int width = AtlasTileSize * AtlasColumns;
        Color[] data = new Color[width * AtlasTileSize];

        for (int tile = 0; tile < AtlasColumns; tile++)
        for (int y = 0; y < AtlasTileSize; y++)
        for (int x = 0; x < AtlasTileSize; x++)
        {
            float n = Hash01(x + tile * 37, y * 11 + tile * 83);
            float n2 = Hash01(x * 7 + tile * 101, y * 13 + tile * 19);
            Color color = tile switch
            {
                0 => TextureNoise(new Color(68, 119, 61), n, 30),       // grass top
                1 => y < 4 ? TextureNoise(new Color(63, 111, 54), n, 24)
                           : TextureNoise(new Color(101, 73, 49), n, 28), // grass side
                2 => TextureNoise(new Color(116, 82, 54), n, 34),       // dirt
                3 => TextureNoise(new Color(120, 127, 132), n, 27),     // stone
                4 => TextureNoise(new Color(213, 191, 139), n, 20),     // sand
                5 => TextureNoise(new Color(112, 72, 42), n, 24),       // bark
                6 => TextureNoise(new Color(48, 112, 52), n, 54),       // leaves
                7 => TextureNoise(new Color(226, 237, 244), n, 15),     // snow
                8 => TextureNoise(new Color(133, 139, 140), n, 30),     // rock
                9 => TextureNoise(new Color(150, 107, 61), n, 22),      // log end
                12 => TextureNoise(new Color(42, 91, 47), n, 40),       // pine needles
                13 => TextureNoise(new Color(224, 220, 195), n, 18),    // birch bark
                14 => TextureNoise(new Color(157, 109, 63), n, 28),     // wood planks
                15 => TextureNoise(new Color(75, 81, 88), n, 24),       // roof shingles
                16 => new Color(89, 164, 197, 255),                     // glass
                17 => TextureNoise(new Color(108, 65, 37), n, 22),      // door
                18 => TextureNoise(new Color(245, 174, 64), n, 18),     // lantern glow
                19 => TextureNoise(new Color(61, 69, 76), n, 18),       // dark metal
                20 => new Color(0, 0, 0, 0),                            // reeds cutout
                _ => new Color(0, 0, 0, 0)
            };

            if (tile == 10)
            {
                bool blade = (x == 4 && y >= 5) || (x == 5 && y >= 2) ||
                             (x == 8 && y >= 6) || (x == 9 && y >= 3) ||
                             (x == 11 && y >= 8) || (x == 6 && y >= 8);
                if (blade)
                    color = new Color(67 + (int)(n * 28), 129 + (int)(n * 42), 48 + (int)(n * 20), 255);
            }
            else if (tile == 11)
            {
                bool stem = (x == 7 && y >= 7) || (x == 6 && y == 11) || (x == 8 && y == 10);
                bool petal = y <= 7 && Math.Abs(x - 7) + Math.Abs(y - 5) <= 3;
                bool center = x == 7 && y == 5;
                if (stem) color = new Color(55, 125, 47, 255);
                if (petal) color = new Color(238, 190 + (int)(n * 35), 66, 255);
                if (center) color = new Color(115, 75, 35, 255);
            }

            if (tile == 3 && (x == 4 || x == 11) && y > 4 && y < 13 && n2 > .38f)
                color = new Color(87, 96, 103);
            if (tile == 5 && x % 5 == 0)
                color = TextureNoise(new Color(78, 48, 30), n, 10);
            if (tile == 6 && n2 > .91f)
                color = new Color(30, 79, 39);
            if (tile == 12 && (x % 4 == 0 || n2 > .93f))
                color = TextureNoise(new Color(28, 76, 39), n, 17);
            if (tile == 13 && x % 5 == 0)
                color = new Color(67, 61, 48);
            if (tile == 14 && (y % 5 == 0 || (x + y * 3) % 13 == 0))
                color = TextureNoise(new Color(105, 68, 40), n, 12);
            if (tile == 15 && (y % 4 == 0 || (x + y) % 11 == 0))
                color = new Color(42, 49, 57);
            if (tile == 16 && (x == 3 || x == 4) && y < 12)
                color = new Color(205, 235, 244, 255);
            if (tile == 17 && (x == 11 && y > 7 && y < 10))
                color = new Color(214, 174, 82, 255);
            if (tile == 17 && (x == 4 || x == 10) && y % 5 == 0)
                color = new Color(68, 42, 27, 255);
            if (tile == 18 && (x <= 2 || x >= 13 || y <= 2 || y >= 13))
                color = new Color(104, 76, 44, 255);
            if (tile == 18 && x >= 6 && x <= 9 && y >= 6 && y <= 9)
                color = new Color(255, 226, 132, 255);
            if (tile == 19 && (x == 3 || x == 12 || y == 3 || y == 12))
                color = new Color(35, 41, 47, 255);
            if (tile == 20)
            {
                bool stemA = x == 4 && y >= 2;
                bool stemB = x == 8 && y >= 5;
                bool stemC = x == 11 && y >= 3;
                bool headA = x >= 3 && x <= 5 && y <= 4;
                bool headB = x >= 7 && x <= 9 && y >= 2 && y <= 4;
                bool headC = x >= 10 && x <= 12 && y <= 5;
                if (stemA || stemB || stemC)
                    color = new Color(55, 117 + (int)(n * 25), 49, 255);
                if (headA || headB || headC)
                    color = new Color(112, 83, 48, 255);
            }
            if (tile == 9)
            {
                int dx = x - 8;
                int dy = y - 8;
                float ring = MathF.Sqrt(dx * dx + dy * dy);
                int rings = (int)(ring * 1.6f) % 4;
                color = rings == 0 ? new Color(111, 76, 43) : TextureNoise(new Color(160, 116, 67), n, 15);
            }

            data[y * width + tile * AtlasTileSize + x] = color;
        }

        var texture = new Texture2D(GraphicsDevice, width, AtlasTileSize, false, SurfaceFormat.Color);
        texture.SetData(data);
        return texture;
    }

    private static Color TextureNoise(Color baseColor, float noise, int amplitude)
    {
        int delta = (int)((noise - .5f) * amplitude);
        return new Color(
            (byte)Math.Clamp(baseColor.R + delta, 0, 255),
            (byte)Math.Clamp(baseColor.G + delta, 0, 255),
            (byte)Math.Clamp(baseColor.B + delta, 0, 255));
    }

    private void BuildSunlightMap()
    {
        for (int x = 0; x < WorldSize; x++)
        for (int z = 0; z < WorldSize; z++)
        {
            float visibility = 1f;
            int baseY = heights[x, z] + 1;

            for (int step = 2; step <= 26; step += 2)
            {
                int sx = (int)MathF.Round(x + .42f * step);
                int sz = (int)MathF.Round(z + .30f * step);
                if (sx < 0 || sx >= WorldSize || sz < 0 || sz >= WorldSize)
                    break;

                float rayHeight = baseY + step * .86f;
                if (heights[sx, sz] > rayHeight)
                {
                    visibility = .82f;
                    break;
                }

                // Tree crowns can cast local shadows even when the terrain is low.
                int treeY = Math.Min(WorldHeight - 1, (int)rayHeight);
                if (treeY < WorldHeight - 1 && blocks[sx, treeY, sz] is 7 or 10 or 12)
                {
                    visibility = .92f;
                    break;
                }
            }

            sunlight[x, z] = visibility;
        }
    }

    private int TextureTile(byte type, Vector3 normal)
    {
        return type switch
        {
            1 when normal.Y > .5f => 0,
            1 => 1,
            2 => 2,
            3 => 3,
            5 => 4,
            6 when Math.Abs(normal.Y) > .5f => 9,
            6 => 5,
            7 or 10 => 6,
            8 => 8,
            11 => 13,
            12 => 12,
            13 => 14,
            14 => 15,
            15 => 16,
            16 => 17,
            17 => 18,
            18 => 19,
            20 => 20,
            9 => 7,
            _ => 3
        };
    }

    private static float StreamCenterX(int z, int lakeX, int lakeZ)
    {
        float distance = z - lakeZ;
        return lakeX - 5f + MathF.Sin(distance * .068f) * 10f - distance * .018f;
    }

    private void BuildWorld()
    {
        const int lakeX = 88;
        const int lakeZ = 72;
        const float lakeRadius = 27f;

        for (int x = 0; x < WorldSize; x++)
        for (int z = 0; z < WorldSize; z++)
        {
            float broad = FractalNoise(x / 68f, z / 68f, 4);
            float detail = FractalNoise(x / 23f + 31f, z / 23f - 13f, 3);
            float fine = ValueNoise(x / 5.0f, z / 5.0f);
            float micro = ValueNoise(x / 2.1f + 12f, z / 2.1f - 27f);
            float ridgeNoise = FractalNoise(x / 42f + 23f, z / 42f - 17f, 3);
            float ridge = 1f - MathF.Abs(ridgeNoise);
            float warpX = FractalNoise(x / 19f + 17f, z / 19f - 8f, 2) * 4.8f;
            float warpZ = FractalNoise(x / 21f - 12f, z / 21f + 31f, 2) * 4.8f;
            float peakA = MathF.Max(0f, 1f - Vector2.Distance(new Vector2(x + warpX, z + warpZ), new Vector2(42, 45)) / 36f);
            float peakB = MathF.Max(0f, 1f - Vector2.Distance(new Vector2(x + warpX, z + warpZ), new Vector2(140, 48)) / 34f);
            float peakC = MathF.Max(0f, 1f - Vector2.Distance(new Vector2(x + warpX, z + warpZ), new Vector2(83, 24)) / 24f);
            float ruggedA = FractalNoise(x / 7.4f + 5f, z / 7.4f - 11f, 3);
            float ruggedB = FractalNoise(x / 3.2f - 17f, z / 3.2f + 4f, 2);
            float mountainLift = peakA * (18f + 8f * ruggedA + 3f * ruggedB)
                               + peakB * (17f + 9f * ruggedA - 2f * ruggedB)
                               + peakC * (12f + 6f * ruggedA + 2f * ruggedB);
            int h = (int)MathF.Round(15f + broad * 10f + detail * 5.2f + (fine - .5f) * 5.0f
                                     + (micro - .5f) * 2.8f + Math.Max(0f, ridge - .55f) * 8f + mountainLift);

            float lakeDistance = Vector2.Distance(new Vector2(x, z), new Vector2(lakeX, lakeZ));
            float streamDistance = z > lakeZ
                ? MathF.Abs(x - StreamCenterX(z, lakeX, lakeZ))
                : float.MaxValue;

            if (lakeDistance < lakeRadius)
            {
                float normalizedDistance = lakeDistance / lakeRadius;
                float bowl = 7.0f + MathF.Pow(normalizedDistance, 1.75f) * 14.5f;
                h = Math.Min(h, (int)bowl);
            }

            // A shallow meandering stream drains the lake into the foreground valley.
            if (streamDistance < 18.0f && z < WorldSize - 2)
            {
                // Long, eased floodplain profile avoids a sharp snap back to untouched hillside.
                float t = streamDistance / 18.0f;
                float channelBed = 10.5f + MathF.Pow(t, 1.8f) * 20.0f;
                h = Math.Min(h, (int)MathF.Round(channelBed));
            }

            h = Math.Clamp(h, 6, 49);
            heights[x, z] = h;

            bool beach = lakeDistance >= lakeRadius * .66f && lakeDistance <= lakeRadius + 2.5f;
            bool streamSand = streamDistance >= 3.8f && streamDistance < 8.5f;
            byte surfaceType = h >= 34 ? (byte)9 : h >= 28 ? (byte)3 : (beach || streamSand) ? (byte)5 : (byte)1;
            for (int y = 0; y <= h; y++)
            {
                if (y == h)
                    blocks[x, y, z] = surfaceType;
                else if (h >= 34 && y >= h - 3)
                    blocks[x, y, z] = 3;
                else if (y >= h - 3)
                    blocks[x, y, z] = 2;
                else
                    blocks[x, y, z] = 3;
            }

            bool lakeWater = lakeDistance < lakeRadius * .76f;
            bool streamWater = streamDistance < 3.8f && z < WorldSize - 2;
            if ((lakeWater || streamWater) && h < WaterLevel - 1)
                blocks[x, WaterLevel, z] = 4;
        }

        // Thick, irregular voxel canopies replace the floating cube-like trees.
        for (int cellX = 6; cellX < WorldSize - 6; cellX += 8)
        for (int cellZ = 6; cellZ < WorldSize - 6; cellZ += 8)
        {
            int x = Math.Clamp(cellX + (int)(Hash01(cellX * 19 + 7, cellZ * 13 + 5) * 9f) - 4, 4, WorldSize - 5);
            int z = Math.Clamp(cellZ + (int)(Hash01(cellX * 23 + 17, cellZ * 11 + 3) * 9f) - 4, 4, WorldSize - 5);
            float roll = Hash01(x * 11 + 3, z * 7 + 19);
            float lakeDistance = Vector2.Distance(new Vector2(x, z), new Vector2(lakeX, lakeZ));
            float forestNoise = ValueNoise(x / 22f + 9f, z / 22f - 17f);
            bool streamBank = z > lakeZ && z < WorldSize - 5 && MathF.Abs(x - StreamCenterX(z, lakeX, lakeZ)) < 8f;
            bool spawnClearing = x >= 60 && x <= 100 && z >= 104 && z <= WorldSize - 4;
            if (roll < .53f - forestNoise * .12f || lakeDistance < lakeRadius + 4f ||
                heights[x, z] < 11 || heights[x, z] > 26 || spawnClearing || streamBank)
                continue;

            int treeHeight = 6 + (int)(Hash01(x, z) * 4);
            float species = Hash01(x * 29 + 3, z * 31 + 7);
            if (species < .36f)
            {
                AddSpruce(x, heights[x, z] + 1, z, treeHeight + 2);
            }
            else
            {
                byte trunk = species < .56f ? (byte)11 : (byte)6;
                AddTree(x, heights[x, z] + 1, z,
                    treeHeight,
                    2 + (int)(Hash01(x * 3 + 17, z * 5 + 29) * 2),
                    trunk);
            }
        }

        // Small stone clusters break up long uninterrupted grass surfaces.
        for (int x = 5; x < WorldSize - 5; x += 13)
        for (int z = 5; z < WorldSize - 5; z += 13)
        {
            if (Hash01(x + 91, z + 17) < .63f || heights[x, z] < 17)
                continue;

            int centerHeight = heights[x, z];
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (dx * dx + dz * dz > 2)
                    continue;

                int px = x + dx;
                int pz = z + dz;
                int surfaceY = heights[px, pz];
                if (Math.Abs(surfaceY - centerHeight) > 2 || surfaceY < 3)
                    continue;

                // Replace the actual terrain surface so the outcrop is embedded, not floating.
                blocks[px, surfaceY, pz] = 8;
                if (dx == 0 && dz == 0)
                    blocks[px, surfaceY - 1, pz] = 8;
            }
        }

        AddCabin();

        // Spawn above the southern meadow with a clear view across the lake and mountain ridge.
        const int spawnX = 82;
        const int spawnZ = 145;
        camera = new Vector3(spawnX + .5f, heights[spawnX, spawnZ] + 8.5f, spawnZ + .5f);
        yaw = -90f;
        pitch = -15f;
    }

    private void AddCabin()
    {
        const int x0 = 104;
        const int z0 = 86;
        const int width = 9;
        const int depth = 9;

        int sum = 0;
        for (int x = x0; x < x0 + width; x++)
        for (int z = z0; z < z0 + depth; z++)
            sum += heights[x, z];

        int floorY = Math.Clamp(sum / (width * depth) + 1, 8, WorldHeight - 12);

        // Flatten a small lakeside pad and lay a solid stone foundation.
        for (int x = x0; x < x0 + width; x++)
        for (int z = z0; z < z0 + depth; z++)
        {
            int oldHeight = heights[x, z];
            if (oldHeight < floorY - 1)
            {
                for (int y = oldHeight + 1; y < floorY; y++)
                    blocks[x, y, z] = 3;
            }

            for (int y = floorY; y < WorldHeight; y++)
                blocks[x, y, z] = 0;

            blocks[x, floorY - 1, z] = 3;
            blocks[x, floorY, z] = 13;
            heights[x, z] = floorY;
        }

        int wallTop = floorY + 4;
        // Timber-frame walls.
        for (int y = floorY + 1; y <= wallTop; y++)
        {
            for (int i = 0; i < width; i++)
            {
                foreach (var pos in new[]
                {
                    (X: x0 + i, Z: z0),
                    (X: x0 + i, Z: z0 + depth - 1),
                    (X: x0, Z: z0 + i),
                    (X: x0 + width - 1, Z: z0 + i)
                })
                {
                    int ox = pos.X - x0;
                    int oz = pos.Z - z0;
                    bool corner = (ox == 0 || ox == width - 1) && (oz == 0 || oz == depth - 1);
                    bool frontDoor = oz == depth - 1 && ox == 4 && y <= floorY + 2;
                    bool frontWindow = oz == depth - 1 && (ox == 2 || ox == 6) && y >= floorY + 2;
                    bool rearWindow = oz == 0 && ox == 4 && y >= floorY + 2;
                    bool sideWindow = (ox == 0 || ox == width - 1) &&
                                      (oz == 2 || oz == 6) && y >= floorY + 2;

                    if (frontDoor)
                        blocks[pos.X, y, pos.Z] = 16;
                    else if (frontWindow || rearWindow || sideWindow)
                        blocks[pos.X, y, pos.Z] = 15;
                    else
                        blocks[pos.X, y, pos.Z] = corner ? (byte)6 : (byte)13;
                }
            }
        }

        // Triangular gable ends.
        for (int rise = 0; rise <= 3; rise++)
        for (int z = z0 + 4 - rise; z <= z0 + 4 + rise; z++)
        {
            int y = wallTop + 1 + rise;
            blocks[x0, y, z] = 13;
            blocks[x0 + width - 1, y, z] = 13;
        }

        // A pitched roof with overhang and a central ridge.
        int roofBase = wallTop + 1;
        for (int rise = 0; rise <= 4; rise++)
        {
            int y = roofBase + rise;
            int zNear = z0 - 1 + rise;
            int zFar = z0 + depth - rise;
            for (int x = x0 - 1; x <= x0 + width; x++)
            {
                blocks[x, y, zNear] = 14;
                blocks[x, y, zFar] = 14;
            }
        }

        // Small stone chimney on the rear roof slope.
        int chimneyX = x0 + 7;
        int chimneyZ = z0 + 1;
        for (int y = roofBase + 1; y <= roofBase + 5; y++)
            blocks[chimneyX, y, chimneyZ] = 3;

        // Porch and two support posts on the player's approach side.
        for (int x = x0 + 3; x <= x0 + 5; x++)
        for (int z = z0 + depth; z <= z0 + depth + 2; z++)
            blocks[x, floorY, z] = 13;

        for (int y = floorY + 1; y <= floorY + 3; y++)
        {
            blocks[x0 + 3, y, z0 + depth + 1] = 6;
            blocks[x0 + 5, y, z0 + depth + 1] = 6;
        }

        for (int x = x0 + 2; x <= x0 + 6; x++)
        for (int z = z0 + depth; z <= z0 + depth + 2; z++)
            blocks[x, floorY + 4, z] = 14;

        // Lanterns frame the front door and porch.
        blocks[x0 + 4, floorY + 3, z0 + depth - 1] = 17;
        blocks[x0 + 3, floorY + 4, z0 + depth + 1] = 17;
        blocks[x0 + 5, floorY + 4, z0 + depth + 1] = 17;

        // Low stone path leading from the porch toward the lake.
        for (int step = 0; step < 8; step++)
        {
            int z = z0 + depth + 3 + step;
            int centerX = (int)MathF.Round(x0 + 4 - step * .35f);
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = centerX + dx;
                int y = heights[x, z];
                if (blocks[x, y, z] != 4)
                    blocks[x, y, z] = 5;
            }
        }

        AddDock();
        AddDockWalkway(floorY);
    }

    private void AddDockWalkway(int cabinFloorY)
    {
        const int startX = 100;
        const int startZ = 82;
        const int endX = 108;
        const int endZ = 100;
        int startY = WaterLevel + 1;
        int endY = cabinFloorY + 1;
        const int segments = 20;

        for (int step = 0; step <= segments; step++)
        {
            float t = step / (float)segments;
            float eased = t * t * (3f - 2f * t);
            int centerX = (int)MathF.Round(MathHelper.Lerp(startX, endX, t));
            int centerZ = (int)MathF.Round(MathHelper.Lerp(startZ, endZ, t));
            int deckY = (int)MathF.Round(MathHelper.Lerp(startY, endY, eased));

            // Two-block-wide boardwalk follows the cove diagonally into the porch path.
            for (int width = 0; width < 2; width++)
            {
                int x = Math.Clamp(centerX + width, 1, WorldSize - 2);
                int z = Math.Clamp(centerZ, 1, WorldSize - 2);

                for (int y = deckY; y < Math.Min(WorldHeight, deckY + 4); y++)
                    blocks[x, y, z] = 0;
                blocks[x, deckY, z] = 13;

                if (step % 3 == 0 && heights[x, z] < deckY - 1)
                {
                    for (int y = heights[x, z] + 1; y < deckY; y++)
                        blocks[x, y, z] = 6;
                }
            }

            // Short rails keep the boardwalk legible against the water.
            if (step % 4 == 0 && step > 1 && step < segments - 1)
            {
                int railX = Math.Clamp(centerX - 1, 1, WorldSize - 2);
                int railZ = Math.Clamp(centerZ, 1, WorldSize - 2);
                blocks[railX, deckY + 1, railZ] = 6;
                blocks[railX, deckY + 2, railZ] = 6;
                blocks[railX + 2, deckY + 1, railZ] = 6;
                blocks[railX + 2, deckY + 2, railZ] = 6;
                if (step == 4 || step == 16)
                {
                    blocks[railX, deckY + 3, railZ] = 17;
                    blocks[railX + 2, deckY + 3, railZ] = 17;
                }
            }
        }
    }

    private void AddDock()
    {
        const int dockX0 = 92;
        const int dockX1 = 101;
        const int dockZ0 = 77;
        const int dockZ1 = 83;
        int deckY = WaterLevel + 1;

        // Timber deck over the cove.
        for (int x = dockX0; x <= dockX1; x++)
        for (int z = dockZ0; z <= dockZ1; z++)
            blocks[x, deckY, z] = 13;

        // Support piles descend to the lake bed.
        int[,] supports = { { dockX0, dockZ0 }, { dockX0, dockZ1 }, { dockX1, dockZ0 }, { dockX1, dockZ1 },
                            { 96, dockZ0 }, { 96, dockZ1 }, { dockX0, 80 }, { dockX1, 80 } };
        for (int i = 0; i < supports.GetLength(0); i++)
        {
            int x = supports[i, 0];
            int z = supports[i, 1];
            int bed = Math.Clamp(heights[x, z], 3, deckY - 1);
            for (int y = bed; y < deckY; y++)
                blocks[x, y, z] = 6;
        }

        // Raised mooring posts with warm lanterns.
        foreach (var post in new[] { (X: dockX0, Z: dockZ0), (X: dockX0, Z: dockZ1),
                                     (X: dockX1, Z: dockZ0), (X: dockX1, Z: dockZ1) })
        {
            blocks[post.X, deckY + 1, post.Z] = 6;
            blocks[post.X, deckY + 2, post.Z] = 6;
            blocks[post.X, deckY + 3, post.Z] = 17;
        }

        // Short timber rails at the back edge keep the dock visually framed.
        for (int x = dockX0 + 2; x <= dockX1 - 2; x += 2)
        {
            blocks[x, deckY + 1, dockZ0] = 6;
            blocks[x, deckY + 2, dockZ0] = 6;
        }

        // A larger rowboat sits just above the lake surface so the transparent water
        // pass cannot hide its deck or gunwales.
        int boatY = WaterLevel + 1;
        int boatCenterX = 86;
        int boatZ = 76;
        int[] halfWidths = [0, 1, 2, 2, 2, 2, 1, 0];

        for (int row = 0; row < halfWidths.Length; row++)
        {
            int half = halfWidths[row];
            int z = boatZ + row;
            for (int dx = -half; dx <= half; dx++)
            {
                int x = boatCenterX + dx;
                blocks[x, boatY, z] = 13;

                // Raised dark gunwales outline the tapered hull.
                if (Math.Abs(dx) == half && half > 0)
                    blocks[x, boatY + 1, z] = 6;
            }
        }

        // Bow and stern tips, plus a broad central bench.
        blocks[boatCenterX, boatY + 1, boatZ] = 6;
        blocks[boatCenterX, boatY + 1, boatZ + 7] = 6;
        for (int dx = -1; dx <= 1; dx++)
            blocks[boatCenterX + dx, boatY + 1, boatZ + 4] = 13;

        // Two oars project from the middle of the hull.
        blocks[boatCenterX - 3, boatY + 1, boatZ + 3] = 6;
        blocks[boatCenterX - 4, boatY + 1, boatZ + 2] = 13;
        blocks[boatCenterX + 3, boatY + 1, boatZ + 3] = 6;
        blocks[boatCenterX + 4, boatY + 1, boatZ + 2] = 13;
    }

    private void AddTree(int x, int groundY, int z, int trunkHeight, int crownRadius, byte trunkType = 6)
    {
        if (groundY + trunkHeight + 5 >= WorldHeight)
            return;

        for (int y = 0; y < trunkHeight; y++)
            blocks[x, groundY + y, z] = trunkType;

        int crownY = groundY + trunkHeight - 1;
        float crownScale = crownRadius * crownRadius * .82f;
        for (int dy = -2; dy <= 3; dy++)
        for (int dx = -crownRadius; dx <= crownRadius; dx++)
        for (int dz = -crownRadius; dz <= crownRadius; dz++)
        {
            float shape = (dx * dx + dz * dz) / crownScale + dy * dy * .16f;
            if (shape > 1.55f)
                continue;

            int px = x + dx;
            int py = crownY + dy;
            int pz = z + dz;
            if (px < 1 || px >= WorldSize - 1 || py < 1 || py >= WorldHeight - 1 || pz < 1 || pz >= WorldSize - 1)
                continue;
            if (blocks[px, py, pz] == 0 && Hash01(px * 3 + 71, pz * 5 + py) > .10f)
                blocks[px, py, pz] = Hash01(px * 7 + py, pz * 11 + 3) < .22f ? (byte)10 : (byte)7;
        }
    }

    private void AddSpruce(int x, int groundY, int z, int trunkHeight)
    {
        int foliageTop = groundY + trunkHeight + 2;
        if (foliageTop + 1 >= WorldHeight)
            return;

        for (int y = 0; y < trunkHeight + 2; y++)
            blocks[x, groundY + y, z] = 6;

        int layers = trunkHeight + 1;
        for (int layer = 0; layer <= layers; layer++)
        {
            float t = layer / (float)layers;
            float radius = 3.45f * (1f - t) + .35f;
            int r = (int)MathF.Ceiling(radius);

            for (int dx = -r; dx <= r; dx++)
            for (int dz = -r; dz <= r; dz++)
            {
                float distance = MathF.Sqrt(dx * dx + dz * dz);
                float irregular = Hash01(x + dx * 7 + layer * 13, z + dz * 9 - layer * 17) * .35f;
                if (distance > radius + irregular)
                    continue;

                int px = x + dx;
                int py = groundY + 2 + layer;
                int pz = z + dz;
                if (px < 1 || px >= WorldSize - 1 || py < groundY + 2 || py >= WorldHeight - 1 ||
                    pz < 1 || pz >= WorldSize - 1)
                    continue;

                if (blocks[px, py, pz] == 0 && Hash01(px * 5 + py, pz * 7 - py) > .06f)
                    blocks[px, py, pz] = 12;
            }
        }

        // A small dark top point makes the conifer silhouette distinct.
        if (foliageTop < WorldHeight - 1 && blocks[x, foliageTop, z] == 0)
            blocks[x, foliageTop, z] = 12;
    }

    private static float Hash01(int x, int z)
    {
        unchecked
        {
            uint n = (uint)(x * 374761393 + z * 668265263);
            n = (n ^ (n >> 13)) * 1274126177u;
            n ^= n >> 16;
            return n / (float)uint.MaxValue;
        }
    }

    private static float ValueNoise(float x, float z)
    {
        int ix = (int)MathF.Floor(x);
        int iz = (int)MathF.Floor(z);
        float tx = x - ix;
        float tz = z - iz;
        tx = tx * tx * (3f - 2f * tx);
        tz = tz * tz * (3f - 2f * tz);

        float a = MathHelper.Lerp(Hash01(ix, iz), Hash01(ix + 1, iz), tx);
        float b = MathHelper.Lerp(Hash01(ix, iz + 1), Hash01(ix + 1, iz + 1), tx);
        return MathHelper.Lerp(a, b, tz);
    }

    private static float FractalNoise(float x, float z, int octaves)
    {
        float result = 0f;
        float amplitude = .58f;
        float total = 0f;
        for (int i = 0; i < octaves; i++)
        {
            result += (ValueNoise(x, z) - .5f) * 2f * amplitude;
            total += amplitude;
            x *= 2.03f;
            z *= 2.03f;
            amplitude *= .5f;
        }
        return result / Math.Max(.001f, total);
    }

    private const int ChunkCount = (WorldSize + ChunkSize - 1) / ChunkSize;

    private void RebuildMeshes()
    {
        foreach (ChunkMesh chunk in terrainChunks.Values)
            chunk.Buffer.Dispose();
        terrainChunks.Clear();
        terrainPrimitiveCount = 0;

        for (int startX = 0; startX < WorldSize; startX += ChunkSize)
        for (int startZ = 0; startZ < WorldSize; startZ += ChunkSize)
            RebuildChunkMesh(startX, startZ);

        RebuildWaterMesh();
    }

    private void RebuildEditedChunks(int x, int z)
    {
        int chunkX = x / ChunkSize;
        int chunkZ = z / ChunkSize;
        var xs = new List<int> { chunkX };
        var zs = new List<int> { chunkZ };

        if (x % ChunkSize == 0 && chunkX > 0)
            xs.Add(chunkX - 1);
        if (x % ChunkSize == ChunkSize - 1 && chunkX < ChunkCount - 1)
            xs.Add(chunkX + 1);
        if (z % ChunkSize == 0 && chunkZ > 0)
            zs.Add(chunkZ - 1);
        if (z % ChunkSize == ChunkSize - 1 && chunkZ < ChunkCount - 1)
            zs.Add(chunkZ + 1);

        foreach (int cx in xs)
        foreach (int cz in zs)
            RebuildChunkMesh(cx * ChunkSize, cz * ChunkSize);
    }

    private void RebuildChunkMesh(int startX, int startZ)
    {
        int chunkX = startX / ChunkSize;
        int chunkZ = startZ / ChunkSize;
        int key = chunkX * ChunkCount + chunkZ;

        if (terrainChunks.TryGetValue(key, out ChunkMesh? previous))
        {
            previous.Buffer.Dispose();
            terrainPrimitiveCount -= previous.PrimitiveCount;
            terrainChunks.Remove(key);
        }

        int endX = Math.Min(startX + ChunkSize, WorldSize);
        int endZ = Math.Min(startZ + ChunkSize, WorldSize);
        var chunkVertices = new List<TerrainVertex>(24_000);

        for (int x = startX; x < endX; x++)
        for (int y = 0; y < WorldHeight; y++)
        for (int z = startZ; z < endZ; z++)
        {
            byte type = blocks[x, y, z];
            if (type == 0 || type == 4)
                continue;

            foreach (FaceDefinition face in Faces)
            {
                int nx = x + face.Dx;
                int ny = y + face.Dy;
                int nz = z + face.Dz;
                if (Inside(nx, ny, nz) && blocks[nx, ny, nz] != 0 && blocks[nx, ny, nz] != 4)
                    continue;

                float variation = .93f + Hash01(x * 17 + y * 5, z * 13 + type) * .13f;
                float faceLight = face.Normal.Y > .5f ? 1.08f
                    : face.Normal.Y < -.5f ? .62f
                    : face.Normal.X != 0 ? .82f : .91f;
                float shadow = face.Normal.Y > .5f ? sunlight[x, z] : 1f;

                AddFace(
                    chunkVertices, face, x, y, z,
                    Tint(Color.White, variation * faceLight * shadow),
                    1f,
                    TextureTile(type, face.Normal));
            }
        }

        // Plants belong to the chunk containing their ground block.
        for (int x = Math.Max(3, startX); x < Math.Min(endX, WorldSize - 3); x++)
        for (int z = Math.Max(3, startZ); z < Math.Min(endZ, WorldSize - 3); z++)
        {
            int y = heights[x, z];
            byte groundType = blocks[x, y, z];
            if (groundType is not (1 or 5) || blocks[x, y + 1, z] != 0)
                continue;

            float roll = Hash01(x * 19 + 5, z * 23 + 11);
            float lakeDistance = Vector2.Distance(new Vector2(x, z), new Vector2(88, 72));
            float streamDistance = z > 72 ? MathF.Abs(x - StreamCenterX(z, 88, 72)) : float.MaxValue;
            bool waterEdge = (lakeDistance > 19f && lakeDistance < 31f) ||
                             (streamDistance > 3.5f && streamDistance < 9.5f);

            if (waterEdge && roll > .42f)
                AddPlantCross(chunkVertices, x, y + 1, z, 20);
            else if (groundType == 1 && roll > .80f)
                AddPlantCross(chunkVertices, x, y + 1, z, 11);
            else if (groundType == 1 && roll > .52f)
                AddPlantCross(chunkVertices, x, y + 1, z, 10);

            // Tiny flattened stones collect in sparse patches, especially beside water.
            float pebbleRoll = Hash01(x * 37 + 97, z * 41 + 13);
            if (groundType is 1 or 5 && pebbleRoll > (waterEdge ? .86f : .994f))
                AddPebblePatch(chunkVertices, x, y + 1, z);
        }

        VertexBuffer? chunkBuffer = null;
        UploadMesh(ref chunkBuffer, chunkVertices, out int chunkPrimitives);
        if (chunkBuffer != null && chunkPrimitives > 0)
        {
            var bounds = new BoundingBox(
                new Vector3(startX, 0, startZ),
                new Vector3(endX, WorldHeight, endZ));
            terrainChunks[key] = new ChunkMesh(chunkBuffer, chunkPrimitives, bounds);
            terrainPrimitiveCount += chunkPrimitives;
        }
    }

    private void RebuildWaterMesh()
    {
        waterVertices.Clear();

        for (int x = 0; x < WorldSize; x++)
        for (int z = 0; z < WorldSize; z++)
        {
            if (blocks[x, WaterLevel, z] == 4 && blocks[x, WaterLevel + 1, z] == 0)
                AddWaterFace(waterVertices, x, WaterLevel, z);
        }

        UploadMesh(ref waterBuffer, waterVertices, out waterPrimitiveCount);
    }

    private bool IsWaterCell(int x, int z) =>
        x >= 0 && x < WorldSize && z >= 0 && z < WorldSize &&
        blocks[x, WaterLevel, z] == 4;

    private void AddWaterFace(List<TerrainVertex> output, int x, int y, int z)
    {
        FaceDefinition face = Faces[2];
        for (int i = 0; i < TriangleOrder.Length; i++)
        {
            Vector3 corner = face.Corners[TriangleOrder[i]];
            float shore = 0f;
            if (corner.X < .5f && !IsWaterCell(x - 1, z)) shore = 1f;
            if (corner.X > .5f && !IsWaterCell(x + 1, z)) shore = 1f;
            if (corner.Z < .5f && !IsWaterCell(x, z - 1)) shore = 1f;
            if (corner.Z > .5f && !IsWaterCell(x, z + 1)) shore = 1f;

            Vector2 localUv = new(corner.X, corner.Z);
            Vector2 atlasUv = new(
                (.035f + localUv.X * .93f) / AtlasColumns,
                .035f + localUv.Y * .93f);

            Color detail = new((byte)(shore * 255f), (byte)255, (byte)255, (byte)218);
            output.Add(new TerrainVertex(
                new Vector3(x + corner.X, y + corner.Y, z + corner.Z),
                detail,
                face.Normal,
                atlasUv));
        }
    }

    private static bool Inside(int x, int y, int z) =>
        x >= 0 && x < WorldSize && y >= 0 && y < WorldHeight && z >= 0 && z < WorldSize;

    private static Color ColorFor(byte type, Vector3 normal)
    {
        // The atlas is the material albedo. Vertex color now carries lighting only,
        // avoiding the old double multiplication that made every material too dark.
        return Color.White;
    }

    private static Color Tint(Color color, float amount) =>
        new(
            (byte)Math.Clamp((int)(color.R * amount), 0, 255),
            (byte)Math.Clamp((int)(color.G * amount), 0, 255),
            (byte)Math.Clamp((int)(color.B * amount), 0, 255),
            color.A);

    private void AddFace(
        List<TerrainVertex> output, FaceDefinition face, int x, int y, int z,
        Color color, float cornerShade, int tile)
    {
        for (int i = 0; i < TriangleOrder.Length; i++)
        {
            Vector3 c = face.Corners[TriangleOrder[i]];
            float ao = AmbientOcclusion(face, x, y, z, c);
            float shade = cornerShade * ao;

            Vector2 localUv = face.Normal.Y != 0
                ? new Vector2(c.X, c.Z)
                : face.Normal.X != 0
                    ? new Vector2(c.Z, c.Y)
                    : new Vector2(c.X, c.Y);
            Vector2 atlasUv = new(
                (tile + .035f + localUv.X * .93f) / AtlasColumns,
                .035f + localUv.Y * .93f);

            output.Add(new TerrainVertex(
                new Vector3(x + c.X, y + c.Y, z + c.Z),
                Tint(color, shade),
                face.Normal,
                atlasUv));
        }
    }

    private void AddPlantCross(List<TerrainVertex> output, int x, int y, int z, int tile)
    {
        float randomA = Hash01(x * 29 + 17, z * 31 + 5);
        float randomB = Hash01(x * 13 + 43, z * 19 + 71);
        float baseWidth = tile == 11 ? .48f : tile == 20 ? .32f : .52f;
        float baseHeight = tile == 11 ? .94f : tile == 20 ? 1.12f : .78f;
        float width = baseWidth * (.82f + randomA * .34f);
        float height = baseHeight * (.84f + randomB * .30f);
        float angle = randomA * MathHelper.TwoPi;
        float leanAngle = randomB * MathHelper.TwoPi;
        float lean = tile == 11 ? .055f : .12f;
        Vector2 axisA = new(MathF.Cos(angle), MathF.Sin(angle));
        Vector2 axisB = new(-axisA.Y, axisA.X);
        Vector3 topLean = new(
            MathF.Cos(leanAngle) * lean,
            0f,
            MathF.Sin(leanAngle) * lean);
        float cx = x + .5f;
        float cz = z + .5f;
        Color tint = tile switch
        {
            10 => new Color(226, 246 + (int)(randomB * 9f), 218),
            20 => new Color(228, 244, 220),
            _ => Color.White
        };

        AddPlantBladePlane(output, cx, cz, y, width, height, axisA, topLean, tile, tint);
        AddPlantBladePlane(output, cx, cz, y, width, height, axisB, topLean, tile, tint);
    }

    private void AddPlantBladePlane(
        List<TerrainVertex> output, float cx, float cz, int y, float width, float height,
        Vector2 axis, Vector3 topLean, int tile, Color tint)
    {
        Vector3 side = new Vector3(axis.X, 0f, axis.Y) * (width * .5f);
        Vector3 center = new(cx, y, cz);
        Vector3 bottomA = center - side;
        Vector3 bottomB = center + side;
        Vector3 topA = bottomA + Vector3.UnitY * height + topLean;
        Vector3 topB = bottomB + Vector3.UnitY * height + topLean;
        Vector3 normal = Vector3.Normalize(new Vector3(axis.Y, 0f, -axis.X));

        AddPlantQuad(output, bottomA, topA, topB, bottomB, normal, tile, tint);
    }

    private static void AddPlantQuad(
        List<TerrainVertex> output, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
        Vector3 normal, int tile, Color tint)
    {
        Vector2[] uv =
        [
            new((tile + .035f) / AtlasColumns, .965f),
            new((tile + .035f) / AtlasColumns, .035f),
            new((tile + .965f) / AtlasColumns, .035f),
            new((tile + .965f) / AtlasColumns, .965f)
        ];
        Vector3[] positions = [a, b, c, d];

        for (int i = 0; i < TriangleOrder.Length; i++)
        {
            int index = TriangleOrder[i];
            output.Add(new TerrainVertex(positions[index], tint, normal, uv[index]));
        }
    }

    private void AddPebblePatch(List<TerrainVertex> output, int x, int y, int z)
    {
        int count = 1 + (int)(Hash01(x * 17 + 31, z * 23 + 11) * 3f);
        for (int i = 0; i < count; i++)
        {
            float seedA = Hash01(x * 41 + i * 17, z * 29 + 7);
            float seedB = Hash01(x * 13 + i * 31, z * 47 + 19);
            float cx = x + .18f + seedA * .64f;
            float cz = z + .18f + seedB * .64f;
            float length = .055f + seedA * .075f;
            float width = .035f + seedB * .050f;
            float angle = seedA * MathHelper.TwoPi;
            Vector2 axis = new(MathF.Cos(angle), MathF.Sin(angle));
            Vector2 side = new(-axis.Y, axis.X);
            Vector3 center = new(cx, y + .018f, cz);
            Vector3 major = new(axis.X, 0f, axis.Y) * length;
            Vector3 minor = new(side.X, 0f, side.Y) * width;
            Vector3[] positions =
            [
                center - major, center - minor, center + major, center + minor
            ];
            Vector2[] uv =
            [
                new((8.5f) / AtlasColumns, .035f),
                new((8.965f) / AtlasColumns, .5f),
                new((8.5f) / AtlasColumns, .965f),
                new((8.035f) / AtlasColumns, .5f)
            ];
            int shade = 194 + (int)(seedB * 50f);
            Color stoneTint = new(shade, shade, Math.Min(255, shade + 3));
            for (int vertex = 0; vertex < TriangleOrder.Length; vertex++)
            {
                int index = TriangleOrder[vertex];
                output.Add(new TerrainVertex(positions[index], stoneTint, Vector3.UnitY, uv[index]));
            }
        }
    }

    private float AmbientOcclusion(FaceDefinition face, int x, int y, int z, Vector3 corner)
    {
        int sx = corner.X < .5f ? -1 : 1;
        int sy = corner.Y < .5f ? -1 : 1;
        int sz = corner.Z < .5f ? -1 : 1;

        int ox = x + face.Dx;
        int oy = y + face.Dy;
        int oz = z + face.Dz;

        int ax, ay, az, bx, by, bz;
        if (face.Dx != 0)
        {
            ax = 0; ay = sy; az = 0;
            bx = 0; by = 0; bz = sz;
        }
        else if (face.Dy != 0)
        {
            ax = sx; ay = 0; az = 0;
            bx = 0; by = 0; bz = sz;
        }
        else
        {
            ax = sx; ay = 0; az = 0;
            bx = 0; by = sy; bz = 0;
        }

        bool sideA = IsSolid(ox + ax, oy + ay, oz + az);
        bool sideB = IsSolid(ox + bx, oy + by, oz + bz);
        bool cornerSolid = IsSolid(ox + ax + bx, oy + ay + by, oz + az + bz);
        int occlusion = sideA && sideB
            ? 3
            : (sideA ? 1 : 0) + (sideB ? 1 : 0) + (cornerSolid ? 1 : 0);

        return 1f - occlusion * .052f;
    }

    private bool IsSolid(int x, int y, int z) =>
        Inside(x, y, z) && blocks[x, y, z] != 0 && blocks[x, y, z] != 4;

    private void UploadMesh(ref VertexBuffer? buffer, List<TerrainVertex> data, out int primitiveCount)
    {
        buffer?.Dispose();
        primitiveCount = data.Count / 3;
        if (data.Count == 0)
        {
            buffer = null;
            return;
        }

        buffer = new VertexBuffer(GraphicsDevice, TerrainVertex.Declaration, data.Count, BufferUsage.WriteOnly);
        buffer.SetData(data.ToArray());
    }

    private static Vector3 Forward(float yawDegrees, float pitchDegrees)
    {
        float yawRadians = MathHelper.ToRadians(yawDegrees);
        float pitchRadians = MathHelper.ToRadians(pitchDegrees);
        return Vector3.Normalize(new Vector3(
            MathF.Cos(yawRadians) * MathF.Cos(pitchRadians),
            MathF.Sin(pitchRadians),
            MathF.Sin(yawRadians) * MathF.Cos(pitchRadians)));
    }

    protected override void Update(GameTime gameTime)
    {
        float dt = (float)Math.Min(gameTime.ElapsedGameTime.TotalSeconds, .05);
        elapsed += dt;
        if (statusMessageTimer > 0f)
        {
            statusMessageTimer -= dt;
            if (statusMessageTimer <= 0f)
                statusMessage = string.Empty;
        }

        KeyboardState keyboard = Keyboard.GetState();
        MouseState mouse = Mouse.GetState();

        if (keyboard.IsKeyDown(Keys.Escape))
        {
            if (worldDirty && !SmokeTest)
                SaveWorld();
            Exit();
            return;
        }

        if (!SmokeTest && Pressed(keyboard, previousKeyboard, Keys.F))
        {
            mouseCaptured = !mouseCaptured;
            IsMouseVisible = !mouseCaptured;
            if (mouseCaptured)
                Mouse.SetPosition(mouseCenterX, mouseCenterY);
        }

        if (!SmokeTest && Pressed(keyboard, previousKeyboard, Keys.F1))
            showHud = !showHud;
        if (!SmokeTest && Pressed(keyboard, previousKeyboard, Keys.F2))
            lightingIndex = (lightingIndex + 1) % LightingProfiles.Length;

        if (!SmokeTest && Pressed(keyboard, previousKeyboard, Keys.F3))
        {
            walkingMode = !walkingMode;
            verticalVelocity = 0f;
            if (walkingMode)
                camera.Y = WalkEyeHeight(camera.X, camera.Z);
            statusMessage = walkingMode ? "WALK MODE" : "FLY BUILD MODE";
            statusMessageTimer = 3f;
        }

        if (!SmokeTest && Pressed(keyboard, previousKeyboard, Keys.F5))
            SaveWorld();

        if (!SmokeTest && Pressed(keyboard, previousKeyboard, Keys.F9))
            LoadWorld();

        if (Pressed(keyboard, previousKeyboard, Keys.D1)) selectedBlock = 1;
        if (Pressed(keyboard, previousKeyboard, Keys.D2)) selectedBlock = 2;
        if (Pressed(keyboard, previousKeyboard, Keys.D3)) selectedBlock = 3;
        if (Pressed(keyboard, previousKeyboard, Keys.D4)) selectedBlock = 4;
        if (Pressed(keyboard, previousKeyboard, Keys.D5)) selectedBlock = 5;
        if (Pressed(keyboard, previousKeyboard, Keys.D6)) selectedBlock = 6;

        if (!SmokeTest && Pressed(keyboard, previousKeyboard, Keys.R))
        {
            camera = new Vector3(WorldSize * .5f, 38f, WorldSize - 13f);
            yaw = -90f;
            pitch = -16f;
        }

        if (!SmokeTest && IsActive && mouseCaptured)
        {
            int dx = mouse.X - mouseCenterX;
            int dy = mouse.Y - mouseCenterY;
            yaw += dx * .13f;
            pitch = Math.Clamp(pitch - dy * .13f, -82f, 82f);
            Mouse.SetPosition(mouseCenterX, mouseCenterY);
        }

        if (!SmokeTest)
        {
            Vector3 forward = Forward(yaw, 0f);
            Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.Up));

            if (walkingMode)
            {
                UpdateWalking(keyboard, dt, forward, right);
            }
            else
            {
                float speed = keyboard.IsKeyDown(Keys.LeftShift) ? 29f : 15f;
                if (keyboard.IsKeyDown(Keys.W)) camera += forward * speed * dt;
                if (keyboard.IsKeyDown(Keys.S)) camera -= forward * speed * dt;
                if (keyboard.IsKeyDown(Keys.A)) camera -= right * speed * dt;
                if (keyboard.IsKeyDown(Keys.D)) camera += right * speed * dt;
                if (keyboard.IsKeyDown(Keys.Space)) camera.Y += speed * dt;
                if (keyboard.IsKeyDown(Keys.LeftControl)) camera.Y -= speed * dt;
            }

            camera.X = Math.Clamp(camera.X, 1f, WorldSize - 1f);
            camera.Y = Math.Clamp(camera.Y, 2f, WorldHeight - 1f);
            camera.Z = Math.Clamp(camera.Z, 1f, WorldSize - 1f);

            if (mouse.LeftButton == ButtonState.Pressed && previousMouse.LeftButton == ButtonState.Released)
                EditWorld(false);
            if (mouse.RightButton == ButtonState.Pressed && previousMouse.RightButton == ButtonState.Released)
                EditWorld(true);
            if (mouse.ScrollWheelValue != previousMouse.ScrollWheelValue)
            {
                int direction = Math.Sign(mouse.ScrollWheelValue - previousMouse.ScrollWheelValue);
                selectedBlock = (selectedBlock - 1 + direction + 6) % 6 + 1;
            }
        }

        previousKeyboard = keyboard;
        previousMouse = mouse;
        base.Update(gameTime);
    }

    private void UpdateWalking(KeyboardState keyboard, float dt, Vector3 forward, Vector3 right)
    {
        Vector3 move = Vector3.Zero;
        if (keyboard.IsKeyDown(Keys.W)) move += forward;
        if (keyboard.IsKeyDown(Keys.S)) move -= forward;
        if (keyboard.IsKeyDown(Keys.D)) move += right;
        if (keyboard.IsKeyDown(Keys.A)) move -= right;

        if (move.LengthSquared() > .0001f)
        {
            move.Normalize();
            float speed = keyboard.IsKeyDown(Keys.LeftShift) ? 8.5f : 5.2f;

            Vector3 candidateX = camera + new Vector3(move.X, 0f, 0f) * speed * dt;
            if (!IntersectsPlayer(candidateX))
                camera.X = candidateX.X;

            Vector3 candidateZ = camera + new Vector3(0f, 0f, move.Z) * speed * dt;
            if (!IntersectsPlayer(candidateZ))
                camera.Z = candidateZ.Z;
        }

        float groundEye = WalkEyeHeight(camera.X, camera.Z);
        bool grounded = camera.Y <= groundEye + .025f && verticalVelocity <= 0f;
        if (grounded)
        {
            camera.Y = groundEye;
            verticalVelocity = 0f;
            if (Pressed(keyboard, previousKeyboard, Keys.Space))
                verticalVelocity = 8.4f;
        }

        // Apply the jump impulse on the same frame it is pressed, or it would be
        // cleared by the grounded check on the next update.
        if (!grounded || verticalVelocity > 0f)
        {
            verticalVelocity -= 23f * dt;
            camera.Y += verticalVelocity * dt;
            if (camera.Y < groundEye)
            {
                camera.Y = groundEye;
                verticalVelocity = 0f;
            }
        }
    }

    private float WalkEyeHeight(float x, float z)
    {
        int bx = Math.Clamp((int)MathF.Floor(x), 0, WorldSize - 1);
        int bz = Math.Clamp((int)MathF.Floor(z), 0, WorldSize - 1);
        int surface = Math.Clamp(heights[bx, bz], 1, WorldHeight - 2);

        // Step onto built surfaces while ignoring foliage and trunks above the ground.
        for (int y = surface + 1; y < WorldHeight - 1; y++)
        {
            byte type = blocks[bx, y, bz];
            if (type == 0 || type == 4 || type is 6 or 7 or 10 or 11 or 12 or 20)
                continue;
            surface = y;
        }

        if (blocks[bx, WaterLevel, bz] == 4 && surface < WaterLevel)
            surface = WaterLevel;

        return surface + 1.68f;
    }

    private bool IntersectsPlayer(Vector3 eye)
    {
        float feet = eye.Y - 1.62f;
        float head = eye.Y - .18f;
        int minY = (int)MathF.Floor(feet + .05f);
        int maxY = (int)MathF.Floor(head);
        int[] sampleX = [(int)MathF.Floor(eye.X - .24f), (int)MathF.Floor(eye.X + .24f)];
        int[] sampleZ = [(int)MathF.Floor(eye.Z - .24f), (int)MathF.Floor(eye.Z + .24f)];

        foreach (int x in sampleX)
        foreach (int z in sampleZ)
        for (int y = minY; y <= maxY; y++)
        {
            if (!Inside(x, y, z))
                continue;
            byte type = blocks[x, y, z];
            if (type != 0 && type != 4 && type != 10 && type != 11 && type != 20)
                return true;
        }

        return false;
    }

    private static bool Pressed(KeyboardState current, KeyboardState previous, Keys key) =>
        current.IsKeyDown(key) && previous.IsKeyUp(key);

    private void EditWorld(bool place)
    {
        Vector3 direction = Forward(yaw, pitch);
        Vector3 previous = camera;
        for (float distance = .3f; distance < 9f; distance += .07f)
        {
            Vector3 point = camera + direction * distance;
            int x = (int)MathF.Floor(point.X);
            int y = (int)MathF.Floor(point.Y);
            int z = (int)MathF.Floor(point.Z);
            if (!Inside(x, y, z) || blocks[x, y, z] == 0 || blocks[x, y, z] == 4)
            {
                previous = point;
                continue;
            }

            if (place)
            {
                int px = (int)MathF.Floor(previous.X);
                int py = (int)MathF.Floor(previous.Y);
                int pz = (int)MathF.Floor(previous.Z);
                if (Inside(px, py, pz) && blocks[px, py, pz] == 0)
                    blocks[px, py, pz] = (byte)(selectedBlock switch { 4 => 5, 5 => 6, 6 => 7, _ => selectedBlock });
            }
            else
            {
                blocks[x, y, z] = 0;
            }

            worldDirty = true;
            statusMessage = "UNSAVED CHANGES";
            statusMessageTimer = 2.5f;
            RebuildEditedChunks(x, z);
            RebuildWaterMesh();
            return;
        }
    }

    private static string WorldSavePath
    {
        get
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HyperCraft");
            return Path.Combine(folder, "World01.hcw");
        }
    }

    private void SaveWorld()
    {
        string path = WorldSavePath;
        string? folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder))
            return;

        try
        {
            Directory.CreateDirectory(folder);
            string temporary = path + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write("HYPERCRAFT_WORLD");
                writer.Write(1);
                writer.Write(WorldSize);
                writer.Write(WorldHeight);

                for (int x = 0; x < WorldSize; x++)
                for (int y = 0; y < WorldHeight; y++)
                for (int z = 0; z < WorldSize; z++)
                    writer.Write(blocks[x, y, z]);

                for (int x = 0; x < WorldSize; x++)
                for (int z = 0; z < WorldSize; z++)
                    writer.Write(heights[x, z]);

                writer.Write(camera.X);
                writer.Write(camera.Y);
                writer.Write(camera.Z);
                writer.Write(yaw);
                writer.Write(pitch);
                writer.Write(selectedBlock);
                writer.Write(lightingIndex);
            }

            File.Move(temporary, path, true);
            worldDirty = false;
            statusMessage = "WORLD SAVED";
            statusMessageTimer = 3f;
        }
        catch (Exception ex)
        {
            statusMessage = "SAVE FAILED";
            statusMessageTimer = 4f;
            if (!SmokeTest)
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "HyperCraft-errors.log"),
                    DateTime.UtcNow.ToString("O") + " SAVE: " + ex + Environment.NewLine);
        }
    }

    private bool TryLoadWorld()
    {
        string path = WorldSavePath;
        if (!File.Exists(path))
            return false;

        try
        {
            // Read and validate into temporary arrays first. A truncated or damaged
            // save must never partially overwrite the freshly generated world.
            byte[,,] loadedBlocks = new byte[WorldSize, WorldHeight, WorldSize];
            int[,] loadedHeights = new int[WorldSize, WorldSize];
            Vector3 loadedCamera;
            float loadedYaw;
            float loadedPitch;
            int loadedSelectedBlock;
            int loadedLightingIndex;

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadString() != "HYPERCRAFT_WORLD" ||
                    reader.ReadInt32() != 1 ||
                    reader.ReadInt32() != WorldSize ||
                    reader.ReadInt32() != WorldHeight)
                    return false;

                for (int x = 0; x < WorldSize; x++)
                for (int y = 0; y < WorldHeight; y++)
                for (int z = 0; z < WorldSize; z++)
                {
                    byte value = reader.ReadByte();
                    if (value > 20)
                        return false;
                    loadedBlocks[x, y, z] = value;
                }

                for (int x = 0; x < WorldSize; x++)
                for (int z = 0; z < WorldSize; z++)
                {
                    int value = reader.ReadInt32();
                    if (value < 0 || value >= WorldHeight)
                        return false;
                    loadedHeights[x, z] = value;
                }

                loadedCamera = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                loadedYaw = reader.ReadSingle();
                loadedPitch = reader.ReadSingle();
                loadedSelectedBlock = reader.ReadInt32();
                loadedLightingIndex = reader.ReadInt32();

                if (stream.Position != stream.Length ||
                    !float.IsFinite(loadedCamera.X) ||
                    !float.IsFinite(loadedCamera.Y) ||
                    !float.IsFinite(loadedCamera.Z) ||
                    !float.IsFinite(loadedYaw) ||
                    !float.IsFinite(loadedPitch))
                    return false;
            }

            for (int x = 0; x < WorldSize; x++)
            for (int y = 0; y < WorldHeight; y++)
            for (int z = 0; z < WorldSize; z++)
                blocks[x, y, z] = loadedBlocks[x, y, z];

            for (int x = 0; x < WorldSize; x++)
            for (int z = 0; z < WorldSize; z++)
                heights[x, z] = loadedHeights[x, z];

            camera = new Vector3(
                Math.Clamp(loadedCamera.X, 1f, WorldSize - 1f),
                Math.Clamp(loadedCamera.Y, 2f, WorldHeight - 1f),
                Math.Clamp(loadedCamera.Z, 1f, WorldSize - 1f));
            yaw = loadedYaw;
            pitch = Math.Clamp(loadedPitch, -82f, 82f);
            selectedBlock = Math.Clamp(loadedSelectedBlock, 1, 6);
            lightingIndex = Math.Clamp(loadedLightingIndex, 0, LightingProfiles.Length - 1);
            worldDirty = false;
            return true;
        }
        catch (Exception ex)
        {
            statusMessage = "SAVE FILE INVALID";
            statusMessageTimer = 4f;
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "HyperCraft-errors.log"),
                    DateTime.UtcNow.ToString("O") + " LOAD: " + ex + Environment.NewLine);
            }
            catch { }
            return false;
        }
    }

    private void LoadWorld()
    {
        if (!TryLoadWorld())
        {
            statusMessage = "NO VALID SAVE";
            statusMessageTimer = 3f;
            return;
        }

        BuildSunlightMap();
        RebuildMeshes();
        statusMessage = "WORLD LOADED";
        statusMessageTimer = 3f;
    }

    protected override void Draw(GameTime gameTime)
    {
        Vector3 lightDirection = Lighting.SunUp;
        Vector3 lightTarget = new(WorldSize * .5f, 19f, WorldSize * .5f);
        Vector3 lightPosition = lightTarget + lightDirection * 230f;
        Matrix lightView = Matrix.CreateLookAt(lightPosition, lightTarget, Vector3.Up);
        Matrix lightProjection = Matrix.CreateOrthographic(220f, 220f, 1f, 460f);
        Matrix lightViewProjection = lightView * lightProjection;

        RenderShadowMap(lightViewProjection);
        GraphicsDevice.SetRenderTarget(null);
        GraphicsDevice.Clear(new Color(80, 148, 211));
        int width = Math.Max(1, GraphicsDevice.PresentationParameters.BackBufferWidth);
        int height = Math.Max(1, GraphicsDevice.PresentationParameters.BackBufferHeight);
        DrawSky(width, height);
        GraphicsDevice.DepthStencilState = DepthStencilState.Default;
        GraphicsDevice.RasterizerState = RasterizerState.CullNone;
        GraphicsDevice.BlendState = BlendState.Opaque;

        Matrix view = Matrix.CreateLookAt(camera, camera + Forward(yaw, pitch), Vector3.Up);
        Matrix projection = Matrix.CreatePerspectiveFieldOfView(
            MathHelper.ToRadians(70f), width / (float)height, .1f, 360f);
        Matrix world = Matrix.Identity;
        Matrix wvp = world * view * projection;

        if (worldEffect != null)
        {
            var frustum = new BoundingFrustum(view * projection);
            SetEffectParameters(wvp, world, lightViewProjection, false);
            GraphicsDevice.BlendState = BlendState.Opaque;

            foreach (ChunkMesh chunk in terrainChunks.Values)
            {
                if (frustum.Contains(chunk.Bounds) != ContainmentType.Disjoint)
                    DrawMesh(chunk.Buffer, chunk.PrimitiveCount);
            }

            if (waterBuffer != null && waterPrimitiveCount > 0)
            {
                SetEffectParameters(wvp, world, lightViewProjection, true);
                GraphicsDevice.BlendState = BlendState.AlphaBlend;
                DrawMesh(waterBuffer, waterPrimitiveCount);
                GraphicsDevice.BlendState = BlendState.Opaque;
            }
        }

        if (showHud)
            DrawHud(width, height);

        if (SmokeTest && !screenshotTaken && elapsed >= 2.5f)
        {
            screenshotTaken = true;
            CaptureSmokeFrame();
            Exit();
        }

        base.Draw(gameTime);
    }

    private void SetEffectParameters(Matrix wvp, Matrix world, Matrix lightViewProjection, bool water)
    {
        worldEffect!.Parameters["WorldViewProjection"].SetValue(wvp);
        worldEffect.Parameters["World"].SetValue(world);
        worldEffect.Parameters["LightViewProjection"].SetValue(lightViewProjection);
        worldEffect.Parameters["BlockAtlas"].SetValue(blockAtlas);
        worldEffect.Parameters["CameraPosition"].SetValue(camera);
        worldEffect.Parameters["BlockAtlas"].SetValue(blockAtlas);
        worldEffect.Parameters["ShadowMap"].SetValue(shadowTarget);
        worldEffect.Parameters["SunDirection"].SetValue(-Lighting.SunUp);
        worldEffect.Parameters["FogColor"].SetValue(ColorToVector3(Lighting.Fog));
        worldEffect.Parameters["AmbientTint"].SetValue(Lighting.AmbientTint);
        worldEffect.Parameters["SunColor"].SetValue(Lighting.SunColor);
        worldEffect.Parameters["SunIntensity"].SetValue(Lighting.SunIntensity);
        worldEffect.Parameters["SkyHorizonColor"].SetValue(ColorToVector3(Lighting.SkyHorizon));
        worldEffect.Parameters["SkyZenithColor"].SetValue(ColorToVector3(Lighting.SkyTop));
        worldEffect.Parameters["Time"].SetValue(elapsed);
        worldEffect.Parameters["WaterMode"].SetValue(water ? 1f : 0f);
    }

    private void RenderShadowMap(Matrix lightViewProjection)
    {
        if (worldEffect == null || shadowTarget == null)
            return;

        // Unbind before using the same texture as a render target.
        worldEffect.Parameters["ShadowMap"].SetValue((Texture2D?)null);
        GraphicsDevice.SetRenderTarget(shadowTarget);
        GraphicsDevice.Clear(Color.White);
        GraphicsDevice.DepthStencilState = DepthStencilState.Default;
        GraphicsDevice.BlendState = BlendState.Opaque;
        GraphicsDevice.RasterizerState = RasterizerState.CullNone;

        EffectTechnique mainTechnique = worldEffect.Techniques["HyperCraft"];
        worldEffect.CurrentTechnique = worldEffect.Techniques["ShadowDepth"];
        worldEffect.Parameters["LightViewProjection"].SetValue(lightViewProjection);

        foreach (ChunkMesh chunk in terrainChunks.Values)
            DrawMesh(chunk.Buffer, chunk.PrimitiveCount);

        worldEffect.CurrentTechnique = mainTechnique;
        GraphicsDevice.SetRenderTarget(null);
        worldEffect.Parameters["ShadowMap"].SetValue(shadowTarget);
    }

    private void DrawMesh(VertexBuffer? buffer, int primitiveCount)
    {
        if (buffer == null || primitiveCount <= 0 || worldEffect == null)
            return;

        GraphicsDevice.SetVertexBuffer(buffer);
        foreach (EffectPass pass in worldEffect.CurrentTechnique.Passes)
        {
            pass.Apply();
            GraphicsDevice.DrawPrimitives(PrimitiveType.TriangleList, 0, primitiveCount);
        }
    }

    private void DrawSky(int width, int height)
    {
        if (spriteBatch == null || pixel == null)
            return;

        LightingProfile scene = Lighting;
        spriteBatch.Begin(
            SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp,
            DepthStencilState.None, RasterizerState.CullNone);

        const int bands = 112;
        for (int i = 0; i < bands; i++)
        {
            float t = i / (float)(bands - 1);
            float blend = t < .58f
                ? SmoothStep(0f, 1f, t / .58f)
                : SmoothStep(0f, 1f, (t - .58f) / .42f);
            Color band = t < .58f
                ? LerpColor(scene.SkyTop, scene.SkyMid, blend)
                : LerpColor(scene.SkyMid, scene.SkyHorizon, blend);
            float skyCoverage = scene.Name == "sunset" || scene.Name == "sunrise" ? .26f : .42f;
            int skyHeight = (int)(height * skyCoverage);
            int y0 = i * skyHeight / bands;
            int y1 = (i + 1) * skyHeight / bands + 1;
            DrawRect(0, y0, width, y1 - y0, band);
        }
        DrawRect(0, (int)(height * .42f), width, height, scene.SkyHorizon);
        spriteBatch.End();

        // Cloud layers are drawn before the sun and moon so the celestial discs
        // remain crisp instead of looking like hollow rings through pale cloud.
        spriteBatch.Begin(
            SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearClamp,
            DepthStencilState.None, RasterizerState.CullNone);
        if (cloudTexture != null)
        {
            int cloudHeight = (int)(height * .25f);
            var cloudRect = new Rectangle(0, (int)(height * .015f), width, cloudHeight);
            spriteBatch.Draw(cloudTexture, cloudRect, scene.CloudTint);
        }
        spriteBatch.End();

        spriteBatch.Begin(
            SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.PointClamp,
            DepthStencilState.None, RasterizerState.CullNone);

        if (scene.ShowStars)
        {
            // A faint diagonal star-cloud gives the night sky depth without a noisy
            // blanket of equally bright pinpoints.
            for (int i = 0; i < 156; i++)
            {
                float t = i / 155f;
                float sx = width * (.06f + t * .88f);
                float center = height * (.085f + MathF.Sin(t * 6.4f + .4f) * .042f);
                float spread = (Hash01(i * 17 + 21, i * 31 + 7) - .5f) * height * .12f;
                float sy = center + spread;
                int alpha = 12 + (int)(Hash01(i * 13 + 9, i * 23 + 3) * 36);
                DrawRect((int)sx, (int)sy, 1, 1, new Color(141, 157, 222, alpha));
            }

            for (int i = 0; i < 190; i++)
            {
                float sx = Hash01(i * 31 + 17, i * 13 + 5) * width;
                float sy = Hash01(i * 19 + 71, i * 29 + 11) * height * .58f;
                int twinkle = 65 + (int)(Hash01(i * 7 + 1, i * 23 + 9) * 135);
                int size = i % 13 == 0 ? 2 : 1;
                DrawRect((int)sx, (int)sy, size, size,
                    new Color(190, 213, 255, twinkle));

                if (i % 47 == 0)
                {
                    DrawRect((int)sx - 3, (int)sy, 7, 1, new Color(181, 201, 255, twinkle / 3));
                    DrawRect((int)sx, (int)sy - 3, 1, 7, new Color(181, 201, 255, twinkle / 3));
                }
            }
        }

        int orbX = (int)(width * scene.OrbX);
        int orbY = (int)(height * scene.OrbY);
        if (scene.Name == "sunset")
        {
            DrawGlowEllipse(orbX, orbY + 42, 265, 92, new Color(255, 65, 48, 13));
            DrawGlowEllipse(orbX, orbY + 16, 180, 62, new Color(255, 103, 54, 16));
            DrawGlowEllipse(orbX, orbY, 96, 40, new Color(255, 166, 83, 20));
            DrawSunHalo(orbX, orbY, 64, new Color(255, 103, 75, 16));
            DrawSunHalo(orbX, orbY, 40, new Color(255, 139, 82, 22));
        }
        else if (scene.Name == "sunrise")
        {
            DrawGlowEllipse(orbX, orbY + 40, 230, 86, new Color(255, 129, 92, 12));
            DrawGlowEllipse(orbX, orbY + 16, 155, 58, new Color(255, 171, 112, 16));
            DrawSunHalo(orbX, orbY, 48, new Color(255, 144, 112, 20));
            DrawSunHalo(orbX, orbY, 30, new Color(255, 203, 154, 36));
        }
        else if (scene.Name == "day")
        {
            DrawSunHalo(orbX, orbY, 54, new Color(255, 210, 150, 14));
            DrawSunHalo(orbX, orbY, 31, new Color(255, 224, 167, 35));
        }
        else
        {
            DrawSunHalo(orbX, orbY, 62, new Color(99, 139, 220, 15));
            DrawSunHalo(orbX, orbY, 39, new Color(133, 165, 231, 25));
        }

        if (scene.ShowOrb)
        {
            if (scene.Name == "sunset")
                DrawSunDisk(orbX, orbY, 31, new Color(255, 229, 174), new Color(255, 117, 67));
            else if (scene.Name == "sunrise")
                DrawSunDisk(orbX, orbY, 25, new Color(255, 241, 205), new Color(255, 162, 112));
            else if (scene.Name == "day")
                DrawSunDisk(orbX, orbY, 17, new Color(255, 251, 232), new Color(255, 211, 151));
            else
                DrawMoonDisk(orbX, orbY);

            if (scene.Name == "night")
            {
                // Craters are baked into DrawMoonDisk; the overlay keeps the moon clean.
                DrawSunHalo(orbX + 4, orbY - 3, 1, new Color(129, 148, 190, 26));
            }
        }
        spriteBatch.End();
    }

    private static Vector3 ColorToVector3(Color color) =>
        new(color.R / 255f, color.G / 255f, color.B / 255f);

    private static Color LerpColor(Color a, Color b, float t) =>
        new(
            (byte)MathHelper.Lerp(a.R, b.R, t),
            (byte)MathHelper.Lerp(a.G, b.G, t),
            (byte)MathHelper.Lerp(a.B, b.B, t),
            (byte)MathHelper.Lerp(a.A, b.A, t));

    private void DrawSunDisk(int centerX, int centerY, int radius, Color top, Color bottom)
    {
        for (int y = -radius; y <= radius; y++)
        {
            float normalized = y / (float)Math.Max(1, radius);
            int halfWidth = (int)(MathF.Sqrt(Math.Max(0f, 1f - normalized * normalized)) * radius);
            float blend = SmoothStep(0f, 1f, (normalized + 1f) * .5f);
            Color stripe = LerpColor(top, bottom, blend);
            int bandDistanceA = Math.Abs(y - (int)(radius * .28f));
            int bandDistanceB = Math.Abs(y + (int)(radius * .34f));
            if (bandDistanceA <= 1 || bandDistanceB == 0)
                stripe = LerpColor(stripe, new Color(255, 179, 111), .20f);
            DrawRect(centerX - halfWidth, centerY + y, halfWidth * 2 + 1, 1, stripe);
        }
    }

    private void DrawMoonDisk(int centerX, int centerY)
    {
        DrawSunHalo(centerX, centerY, 13, new Color(232, 240, 255, 255));
        // Low-contrast craters are intentionally tiny, only visible on close inspection.
        DrawSunHalo(centerX + 4, centerY - 3, 3, new Color(129, 148, 190, 48));
        DrawSunHalo(centerX - 4, centerY + 3, 2, new Color(129, 148, 190, 38));
        DrawSunHalo(centerX + 1, centerY + 6, 1, new Color(129, 148, 190, 52));
    }

    private void DrawGlowEllipse(int centerX, int centerY, int radiusX, int radiusY, Color color)
    {
        for (int y = -radiusY; y <= radiusY; y++)
        {
            float normalizedY = y / (float)radiusY;
            int halfWidth = (int)(radiusX * MathF.Sqrt(Math.Max(0f, 1f - normalizedY * normalizedY)));
            byte alpha = (byte)(color.A * (1f - MathF.Abs(normalizedY) * .42f));
            DrawRect(centerX - halfWidth, centerY + y, halfWidth * 2 + 1, 1,
                new Color(color.R, color.G, color.B, alpha));
        }
    }

    private Texture2D CreateCloudTexture()
    {
        const int width = 1024;
        const int height = 384;
        Color[] pixels = new Color[width * height];

        // Rounded, overlapping cumulus puffs. Each tuple is centre X/Y and radius X/Y.
        (float X, float Y, float RX, float RY)[] puffs =
        [
            (48, 174, 38, 29), (94, 147, 45, 40), (145, 178, 42, 29),
            (235, 198, 32, 24), (282, 166, 42, 36), (335, 190, 35, 26),
            (382, 226, 29, 17), (421, 207, 34, 24), (466, 229, 27, 17),
            (507, 198, 31, 21), (556, 225, 34, 18), (589, 187, 24, 17),
            (704, 224, 27, 18), (749, 207, 32, 22), (789, 229, 26, 17),
            (828, 190, 34, 25), (870, 157, 43, 37), (924, 140, 49, 42),
            (976, 178, 38, 29)
        ];

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float density = 0f;
            float underside = 0f;

            foreach (var puff in puffs)
            {
                float dx = (x - puff.X) / puff.RX;
                float dy = (y - puff.Y) / puff.RY;
                float distance = dx * dx + dy * dy;

                // Small edge turbulence keeps the silhouettes from looking like perfect circles.
                float turbulence = (ValueNoise(x / 21f + puff.X, y / 12f + puff.Y) - .5f) * .20f;
                float edgeDetail = (ValueNoise(x / 5.5f + puff.Y, y / 4.5f + puff.X) - .5f) * .045f;
                float puffDensity = 1f - distance + turbulence + edgeDetail;
                density = MathF.Max(density, puffDensity);

                if (dy > .15f)
                    underside = MathF.Max(underside, (dy - .15f) * MathF.Max(0f, puffDensity));
            }

            float alpha = SmoothStep(-.03f, .30f, density) * .19f;
            float topLight = 1f - SmoothStep(-.1f, .9f, underside) * .28f;
            float edge = SmoothStep(0f, .055f, x / (float)width)
                       * (1f - SmoothStep(.945f, 1f, x / (float)width));
            alpha *= edge;

            if (alpha < .008f)
            {
                pixels[y * width + x] = Color.Transparent;
                continue;
            }

            pixels[y * width + x] = new Color(
                (byte)(248f * topLight),
                (byte)(249f * topLight),
                (byte)(255f * topLight),
                (byte)(alpha * 255f));
        }

        var texture = new Texture2D(GraphicsDevice, width, height, false, SurfaceFormat.Color);
        texture.SetData(pixels);
        return texture;
    }

    private static float SmoothStep(float edge0, float edge1, float value)
    {
        float t = MathHelper.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private void DrawCloud(int x, int y, float scale, Color color)
    {
        int s = Math.Max(1, (int)MathF.Round(scale * 10f));

        // Pixel-stepped cumulus silhouette with a shaded underside and bright upper lobes.
        int[] left = [12, 7, 3, 0, 1, 5, 10];
        int[] width = [7, 17, 25, 29, 27, 21, 13];
        for (int row = 0; row < left.Length; row++)
        {
            byte alpha = row >= 5 ? (byte)(color.A * .78f) : color.A;
            Color rowColor = new((int)color.R, (int)color.G, (int)color.B, (int)alpha);
            DrawRect(x + left[row] * s, y + row * s, width[row] * s, s + 1, rowColor);
        }

        Color highlight = new(255, 255, 255, (int)Math.Min(220, color.A + 45));
        DrawRect(x + 8 * s, y + 2 * s, 7 * s, s, highlight);
        DrawRect(x + 18 * s, y + 3 * s, 6 * s, s, highlight);

        Color underside = new(147, 177, 199, (int)(color.A * .48f));
        DrawRect(x + 7 * s, y + 6 * s, 17 * s, s, underside);
    }

    private void DrawSunHalo(int centerX, int centerY, int radius, Color color)
    {
        for (int y = -radius; y <= radius; y++)
        {
            int halfWidth = (int)MathF.Sqrt(Math.Max(0, radius * radius - y * y));
            byte alpha = (byte)(color.A * (1f - MathF.Abs(y) / (float)Math.Max(1, radius) * .20f));
            DrawRect(centerX - halfWidth, centerY + y, halfWidth * 2 + 1, 1,
                new Color(color.R, color.G, color.B, alpha));
        }
    }

    private void DrawHud(int width, int height)
    {
        if (spriteBatch == null || pixel == null)
            return;

        spriteBatch.Begin(
            SpriteSortMode.Deferred,
            BlendState.AlphaBlend,
            SamplerState.PointClamp,
            DepthStencilState.None,
            RasterizerState.CullNone);

        DrawRect(18, 18, 270, 70, new Color(9, 18, 29, 190));
        DrawRect(18, 18, 4, 70, new Color(108, 194, 143));
        DrawText("HYPERCRAFT", 32, 25, 3, new Color(245, 250, 255));
        DrawText("WORLD 01  /  " + Lighting.Name, 32, 53, 2, new Color(155, 204, 225));

        DrawRect(18, 98, 430, 54, new Color(9, 18, 29, 150));
        DrawText("WASD MOVE  MOUSE LOOK  SHIFT RUN", 28, 106, 2, new Color(231, 242, 249));
        DrawText("F3 WALK/FLY  F2 TIME  F5 SAVE  F9 LOAD", 28, 130, 2, new Color(190, 211, 227));

        int slotSize = 46;
        int gap = 5;
        int total = 6 * slotSize + 5 * gap;
        int startX = (width - total) / 2;
        int y = height - 68;

        DrawRect(startX - 12, y - 10, total + 24, 58, new Color(7, 13, 20, 190));
        int[] atlasSwatches = [0, 2, 3, 4, 5, 6];

        for (int i = 0; i < 6; i++)
        {
            int x = startX + i * (slotSize + gap);
            DrawRect(x - 2, y - 2, slotSize + 4, slotSize + 4,
                i + 1 == selectedBlock ? new Color(255, 205, 99) : new Color(81, 101, 119));
            DrawRect(x, y, slotSize, slotSize, new Color(29, 42, 55));
            if (blockAtlas != null)
            {
                var destination = new Rectangle(x + 8, y + 7, 30, 29);
                var source = new Rectangle(atlasSwatches[i] * AtlasTileSize, 0, AtlasTileSize, AtlasTileSize);
                spriteBatch.Draw(blockAtlas, destination, source, Color.White);
            }
            DrawText(((char)('1' + i)).ToString(), x + 19, y + 35, 1, Color.White);
        }

        int cx = width / 2;
        int cy = height / 2;
        DrawRect(cx - 10, cy - 1, 20, 2, new Color(0, 0, 0, 155));
        DrawRect(cx - 1, cy - 10, 2, 20, new Color(0, 0, 0, 155));
        DrawRect(cx - 8, cy, 16, 1, Color.White);
        DrawRect(cx, cy - 8, 1, 16, Color.White);

        spriteBatch.End();
    }

    private void DrawRect(int x, int y, int width, int height, Color color) =>
        spriteBatch!.Draw(pixel!, new Rectangle(x, y, width, height), color);

    private void DrawText(string text, int x, int y, int scale, Color color)
    {
        int cursor = x;
        foreach (char raw in text)
        {
            char c = char.ToUpperInvariant(raw);
            if (TinyFont.TryGetValue(c, out string? bits))
            {
                for (int i = 0; i < bits.Length; i++)
                {
                    if (bits[i] == '1')
                    {
                        int px = cursor + (i % 3) * scale;
                        int py = y + (i / 3) * scale;
                        DrawRect(px, py, scale, scale, color);
                    }
                }
            }
            cursor += 4 * scale;
        }
    }

    private static readonly Dictionary<char, string> TinyFont = new()
    {
        ['A']="010101111101101", ['B']="110101110101110", ['C']="011100100100011",
        ['D']="110101101101110", ['E']="111100110100111", ['F']="111100110100100",
        ['G']="011100101101011", ['H']="101101111101101", ['I']="111010010010111",
        ['J']="001001001101010", ['K']="101101110101101", ['L']="100100100100111",
        ['M']="101111111101101", ['N']="101111111111101", ['O']="010101101101010",
        ['P']="110101110100100", ['Q']="010101101111011", ['R']="110101110101101",
        ['S']="011100010001110", ['T']="111010010010010", ['U']="101101101101111",
        ['V']="101101101101010", ['W']="101101111111101", ['X']="101101010101101",
        ['Y']="101101010010010", ['Z']="111001010100111",
        ['0']="111101101101111", ['1']="010110010010111", ['2']="110001010100111",
        ['3']="110001010001110", ['4']="101101111001001", ['5']="111100110001110",
        ['6']="011100110101010", ['7']="111001010010010", ['8']="010101010101010",
        ['9']="010101011001110",
        [' '] = "000000000000000", ['/']="001001010100100", ['-']="000000111000000",
        [':']="000010000010000", ['.']="000000000000010"
    };

    private void CaptureSmokeFrame()
    {
        string output = Environment.GetEnvironmentVariable("HYPERCRAFT_TEST_OUTPUT") ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(output);
        string imagePath = Path.Combine(output, "HyperCraft-" + Lighting.Name + ".png");

        try
        {
            int width = GraphicsDevice.PresentationParameters.BackBufferWidth;
            int height = GraphicsDevice.PresentationParameters.BackBufferHeight;
            Color[] pixels = new Color[width * height];
            GraphicsDevice.GetBackBufferData(pixels);

            using (var image = new Texture2D(GraphicsDevice, width, height, false, SurfaceFormat.Color))
            {
                image.SetData(pixels);
                using var stream = File.Create(imagePath);
                image.SaveAsPng(stream, width, height);
            }

            Color background = pixels[0];
            long changed = 0;
            HashSet<int> colors = [];
            for (int i = 0; i < pixels.Length; i++)
            {
                Color c = pixels[i];
                if (Math.Abs(c.R - background.R) + Math.Abs(c.G - background.G) + Math.Abs(c.B - background.B) > 28)
                    changed++;
                if (i % 23 == 0)
                    colors.Add((c.R << 16) | (c.G << 8) | c.B);
            }

            WriteSmokeLog("renderer: MonoGame WindowsDX / Direct3D 11");
            WriteSmokeLog("adapter: " + GraphicsDevice.Adapter.Description);
            WriteSmokeLog("shader: HLSL .fx compiled by MGFXC DirectX_11 profile");
            WriteSmokeLog("scene: " + Lighting.Name);
            WriteSmokeLog("sun_intensity: " + Lighting.SunIntensity);
            WriteSmokeLog("graphics_profile: " + GraphicsDevice.GraphicsProfile);
            WriteSmokeLog("terrain_primitives: " + terrainPrimitiveCount);
            WriteSmokeLog("water_primitives: " + waterPrimitiveCount);
            WriteSmokeLog("frame_size: " + width + "x" + height);
            WriteSmokeLog("non_background_pixels: " + changed);
            WriteSmokeLog("sampled_unique_colors: " + colors.Count);
            WriteSmokeLog("screenshot: " + imagePath);

            bool passed = terrainPrimitiveCount > 1000 && changed > 100_000 && colors.Count > 40;
            WriteSmokeLog(passed
                ? "VISUAL_TEST_PASSED: " + Lighting.Name + " terrain, sky and lighting rendered."
                : "VISUAL_TEST_FAILED: " + Lighting.Name + " framebuffer is blank, flat, or the terrain mesh is missing.");
            if (!passed)
                Environment.ExitCode = 1;
        }
        catch (Exception ex)
        {
            WriteSmokeLog("SCREENSHOT_ERROR: " + ex);
            Environment.ExitCode = 1;
        }
    }

    private void WriteSmokeLog(string message)
    {
        string output = Environment.GetEnvironmentVariable("HYPERCRAFT_TEST_OUTPUT") ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(output);
        File.AppendAllText(Path.Combine(output, "HyperCraft-runtime.txt"), message + Environment.NewLine);
    }

    protected override void UnloadContent()
    {
        foreach (ChunkMesh chunk in terrainChunks.Values)
            chunk.Buffer.Dispose();
        terrainChunks.Clear();
        waterBuffer?.Dispose();
        worldEffect?.Dispose();
        pixel?.Dispose();
        blockAtlas?.Dispose();
        cloudTexture?.Dispose();
        shadowTarget?.Dispose();
        spriteBatch?.Dispose();
        base.UnloadContent();
    }
}

internal sealed class ChunkMesh
{
    public VertexBuffer Buffer { get; }
    public int PrimitiveCount { get; }
    public BoundingBox Bounds { get; }

    public ChunkMesh(VertexBuffer buffer, int primitiveCount, BoundingBox bounds)
    {
        Buffer = buffer;
        PrimitiveCount = primitiveCount;
        Bounds = bounds;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct TerrainVertex : IVertexType
{
    public Vector3 Position;
    public Color Color;
    public Vector3 Normal;
    public Vector2 TexCoord;

    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Color, VertexElementUsage.Color, 0),
        new VertexElement(16, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
        new VertexElement(28, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0));

    public TerrainVertex(Vector3 position, Color color, Vector3 normal, Vector2 texCoord)
    {
        Position = position;
        Color = color;
        Normal = normal;
        TexCoord = texCoord;
    }

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}
