using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace HyperCraft;

internal static class Program
{
    private static void Main(string[] args)
    {
        HyperCraftGame.SmokeTest = args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase);
        try
        {
            var native = new NativeWindowSettings
            {
                ClientSize = new Vector2i(1440, 900),
                Title = "HyperCraft",
                APIVersion = new Version(3, 3),
                Profile = ContextProfile.Core,
                Flags = ContextFlags.ForwardCompatible,
                WindowState = WindowState.Normal
            };
            using var game = new HyperCraftGame(GameWindowSettings.Default, native);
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

internal sealed class HyperCraftGame : GameWindow
{
    public static bool SmokeTest { get; set; }
    private bool smokeScreenshotTaken;
    private const int WorldX = 64, WorldZ = 64, WorldY = 48;
    private readonly byte[,,] blocks = new byte[WorldX, WorldY, WorldZ];
    private readonly Random random = new(90210);
    private int vao, vbo, shader, vertexCount, width = 1440, height = 900;
    private Matrix4 projection;
    private Vector3 camera = new(32, 27, 48);
    private float yaw = -90, pitch = -22;
    private bool firstMouse = true;
    private Vector2 lastMouse;
    private double elapsed;
    private int selectedBlock = 1;

    private const string VertexShader = """
        #version 330 core
        layout(location=0) in vec3 aPosition;
        layout(location=1) in vec3 aNormal;
        layout(location=2) in vec3 aColor;
        uniform mat4 uMVP;
        uniform mat4 uModel;
        out vec3 vNormal;
        out vec3 vColor;
        out float vDistance;
        void main() {
            vec4 world = vec4(aPosition,1.0) * uModel;
            gl_Position = vec4(aPosition,1.0) * uMVP;
            vNormal = aNormal * mat3(transpose(inverse(uModel)));
            vColor = aColor;
            vDistance = length(world.xyz);
        }
        """;

    private const string FragmentShader = """
        #version 330 core
        in vec3 vNormal;
        in vec3 vColor;
        in float vDistance;
        out vec4 FragColor;
        uniform vec3 uLightDir;
        uniform float uTime;
        void main() {
            vec3 n = normalize(vNormal);
            float diffuse = max(dot(n, normalize(-uLightDir)), 0.0);
            float skyBounce = 0.18 + 0.12 * max(n.y, 0.0);
            float sun = 0.72 * diffuse;
            vec3 lit = vColor * (skyBounce + sun);
            float distanceFog = smoothstep(28.0, 88.0, vDistance);
            vec3 fogColor = vec3(0.53,0.72,0.88);
            lit = mix(lit, fogColor, distanceFog * 0.78);
            lit = vec3(1.0) - exp(-lit * 1.18);
            FragColor = vec4(pow(lit, vec3(1.0/2.2)), 1.0);
        }
        """;

    public HyperCraftGame(GameWindowSettings gameSettings, NativeWindowSettings nativeSettings)
        : base(gameSettings, nativeSettings) { }

    protected override void OnLoad()
    {
        base.OnLoad();
        CursorState = CursorState.Grabbed;
        GL.ClearColor(0.53f, 0.72f, 0.88f, 1f);
        GL.Enable(EnableCap.DepthTest);
        GL.Enable(EnableCap.CullFace);
        GL.CullFace(TriangleFace.Back);
        GL.FrontFace(FrontFaceDirection.Ccw);
        GL.Enable(EnableCap.Multisample);
        GL.Enable(EnableCap.FramebufferSrgb);
        BuildWorld();
        BuildMesh();
        shader = CreateShader(VertexShader, FragmentShader);
        GL.GenVertexArrays(1, out vao);
        GL.GenBuffers(1, out vbo);
        GL.BindVertexArray(vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, meshData.Length * sizeof(float), meshData, BufferUsageHint.StaticDraw);
        int stride = 9 * sizeof(float);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, 3 * sizeof(float));
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, stride, 6 * sizeof(float));
        GL.EnableVertexAttribArray(2);
        ResizeProjection();
    }

    private float[] meshData = [];

    private void BuildWorld()
    {
        for (int x = 0; x < WorldX; x++)
        for (int z = 0; z < WorldZ; z++)
        {
            double hills = Math.Sin(x * 0.17) * 3.2 + Math.Cos(z * 0.13) * 3.0
                         + Math.Sin((x + z) * 0.075) * 4.2
                         + Math.Cos((x - z) * 0.21) * 1.4;
            int top = Math.Clamp((int)(13 + hills), 5, 28);
            for (int y = 0; y <= top; y++)
                blocks[x, y, z] = (byte)(y == top ? 1 : y > top - 4 ? 2 : 3);

            if (top > 14 && (x * 13 + z * 7) % 37 == 0)
                MakeTree(x, top + 1, z);
        }
        // A small reflective-looking lake basin with a bright sand edge.
        for (int x = 37; x < 51; x++)
        for (int z = 7; z < 22; z++)
        {
            int ground = Surface(x, z);
            if (ground > 0 && ground < 17)
            {
                for (int y = ground; y <= 16; y++) blocks[x, y, z] = 4;
                blocks[x, ground - 1, z] = 5;
            }
        }
    }

    private int Surface(int x, int z)
    {
        for (int y = WorldY - 1; y >= 0; y--)
            if (blocks[x, y, z] != 0) return y;
        return -1;
    }

    private void MakeTree(int x, int y, int z)
    {
        if (x < 2 || z < 2 || x >= WorldX - 2 || z >= WorldZ - 2 || y + 7 >= WorldY) return;
        for (int i = 0; i < 5; i++) blocks[x, y + i, z] = 6;
        for (int dy = 2; dy <= 6; dy++)
        for (int dx = -2; dx <= 2; dx++)
        for (int dz = -2; dz <= 2; dz++)
        {
            if (Math.Abs(dx) + Math.Abs(dz) + Math.Max(0, dy - 4) > 5) continue;
            if (blocks[x + dx, y + dy, z + dz] == 0) blocks[x + dx, y + dy, z + dz] = 7;
        }
    }

    private static readonly (int x,int y,int z, Vector3 n, int[,] corners)[] Faces =
    [
        (1,0,0, Vector3.UnitX, new int[,]{{1,0,0},{1,1,0},{1,1,1},{1,0,1}}),
        (-1,0,0,-Vector3.UnitX,new int[,]{{0,0,1},{0,1,1},{0,1,0},{0,0,0}}),
        (0,1,0, Vector3.UnitY,new int[,]{{0,1,1},{1,1,1},{1,1,0},{0,1,0}}),
        (0,-1,0,-Vector3.UnitY,new int[,]{{0,0,0},{1,0,0},{1,0,1},{0,0,1}}),
        (0,0,1, Vector3.UnitZ,new int[,]{{1,0,1},{1,1,1},{0,1,1},{0,0,1}}),
        (0,0,-1,-Vector3.UnitZ,new int[,]{{0,0,0},{0,1,0},{1,1,0},{1,0,0}})
    ];
    private readonly List<float> vertices = [];

    private void BuildMesh()
    {
        vertices.Clear();
        int[] tri = [0,1,2,0,2,3];
        for (int x = 0; x < WorldX; x++)
        for (int y = 0; y < WorldY; y++)
        for (int z = 0; z < WorldZ; z++)
        {
            byte type = blocks[x,y,z];
            if (type == 0) continue;
            Vector3 color = ColorFor(type);
            foreach (var f in Faces)
            {
                int nx=x+f.x, ny=y+f.y, nz=z+f.z;
                if (nx>=0 && nx<WorldX && ny>=0 && ny<WorldY && nz>=0 && nz<WorldZ && blocks[nx,ny,nz]!=0)
                    continue;
                for (int i = 0; i < 6; i++)
                {
                    int c = tri[i];
                    vertices.Add(x + f.corners[c,0]);
                    vertices.Add(y + f.corners[c,1]);
                    vertices.Add(z + f.corners[c,2]);
                    vertices.Add(f.n.X); vertices.Add(f.n.Y); vertices.Add(f.n.Z);
                    float shade = f.y == -1 ? .72f : f.x != 0 ? .83f : f.z != 0 ? .9f : 1f;
                    vertices.Add(color.X*shade); vertices.Add(color.Y*shade); vertices.Add(color.Z*shade);
                }
            }
        }
        meshData = vertices.ToArray();
        vertexCount = meshData.Length / 9;
    }

    private static Vector3 ColorFor(byte type) => type switch
    {
        1 => new Vector3(.28f,.68f,.22f),
        2 => new Vector3(.43f,.30f,.19f),
        3 => new Vector3(.39f,.41f,.45f),
        4 => new Vector3(.16f,.48f,.78f),
        5 => new Vector3(.78f,.69f,.43f),
        6 => new Vector3(.38f,.23f,.11f),
        7 => new Vector3(.12f,.43f,.13f),
        _ => Vector3.One
    };

    private static int CreateShader(string vs, string fs)
    {
        int v = GL.CreateShader(ShaderType.VertexShader);
        GL.ShaderSource(v, vs); GL.CompileShader(v);
        GL.GetShader(v, ShaderParameter.CompileStatus, out int ok);
        if (ok == 0) throw new Exception("Vertex shader: " + GL.GetShaderInfoLog(v));
        int f = GL.CreateShader(ShaderType.FragmentShader);
        GL.ShaderSource(f, fs); GL.CompileShader(f);
        GL.GetShader(f, ShaderParameter.CompileStatus, out ok);
        if (ok == 0) throw new Exception("Fragment shader: " + GL.GetShaderInfoLog(f));
        int p = GL.CreateProgram();
        GL.AttachShader(p,v); GL.AttachShader(p,f); GL.LinkProgram(p);
        GL.GetProgram(p, GetProgramParameterName.LinkStatus, out ok);
        if (ok == 0) throw new Exception("Shader link: " + GL.GetProgramInfoLog(p));
        GL.DeleteShader(v); GL.DeleteShader(f);
        return p;
    }

    private Vector3 Forward()
    {
        float yr = MathHelper.DegreesToRadians(yaw), pr = MathHelper.DegreesToRadians(pitch);
        return Vector3.Normalize(new Vector3(MathF.Cos(yr)*MathF.Cos(pr), MathF.Sin(pr), MathF.Sin(yr)*MathF.Cos(pr)));
    }

    protected override void OnUpdateFrame(FrameEventArgs args)
    {
        base.OnUpdateFrame(args);
        elapsed += args.Time;
        if (!IsFocused) return;
        float dt = (float)Math.Min(args.Time, .04);
        var input = KeyboardState;
        if (input.IsKeyDown(Keys.Escape)) Close();
        if (input.IsKeyPressed(Keys.F)) CursorState = CursorState == CursorState.Grabbed ? CursorState.Normal : CursorState.Grabbed;
        Vector3 forward = Forward();
        Vector3 flat = Vector3.Normalize(new Vector3(forward.X,0,forward.Z));
        Vector3 right = Vector3.Normalize(Vector3.Cross(flat, Vector3.UnitY));
        float speed = input.IsKeyDown(Keys.LeftShift) ? 18 : 9;
        if (input.IsKeyDown(Keys.W)) camera += flat * speed * dt;
        if (input.IsKeyDown(Keys.S)) camera -= flat * speed * dt;
        if (input.IsKeyDown(Keys.A)) camera -= right * speed * dt;
        if (input.IsKeyDown(Keys.D)) camera += right * speed * dt;
        if (input.IsKeyDown(Keys.Space)) camera.Y += speed * dt;
        if (input.IsKeyDown(Keys.LeftControl)) camera.Y -= speed * dt;
        camera.X = Math.Clamp(camera.X, 1, WorldX-1);
        camera.Y = Math.Clamp(camera.Y, 2, WorldY-1);
        camera.Z = Math.Clamp(camera.Z, 1, WorldZ-1);
        if (input.IsKeyPressed(Keys.D1)) selectedBlock=1;
        if (input.IsKeyPressed(Keys.D2)) selectedBlock=2;
        if (input.IsKeyPressed(Keys.D3)) selectedBlock=3;
        if (input.IsKeyPressed(Keys.D4)) selectedBlock=5;
        if (input.IsKeyPressed(Keys.D5)) selectedBlock=6;
        if (input.IsKeyPressed(Keys.D6)) selectedBlock=7;
        if (input.IsKeyPressed(Keys.R)) { camera = new Vector3(32,27,48); yaw=-90; pitch=-22; }
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        base.OnMouseMove(e);
        if (CursorState != CursorState.Grabbed) return;
        if (firstMouse) { lastMouse = e.Position; firstMouse=false; return; }
        Vector2 delta = e.Position - lastMouse;
        lastMouse = e.Position;
        yaw += delta.X * .12f;
        pitch = Math.Clamp(pitch - delta.Y * .12f, -88f, 88f);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (CursorState != CursorState.Grabbed) { CursorState=CursorState.Grabbed; firstMouse=true; return; }
        Vector3 dir=Forward();
        for (float t=.3f;t<8;t+=.12f)
        {
            Vector3 p=camera+dir*t;
            int x=(int)MathF.Floor(p.X), y=(int)MathF.Floor(p.Y), z=(int)MathF.Floor(p.Z);
            if (x<0||x>=WorldX||y<0||y>=WorldY||z<0||z>=WorldZ||blocks[x,y,z]==0) continue;
            if (e.Button==MouseButton.Left) blocks[x,y,z]=0;
            else if (e.Button==MouseButton.Right)
            {
                Vector3 prev=camera+dir*(t-.16f);
                int bx=(int)MathF.Floor(prev.X), by=(int)MathF.Floor(prev.Y), bz=(int)MathF.Floor(prev.Z);
                if (bx>=0&&bx<WorldX&&by>=0&&by<WorldY&&bz>=0&&bz<WorldZ&&blocks[bx,by,bz]==0)
                    blocks[bx,by,bz]=(byte)selectedBlock;
            }
            RebuildGpuMesh();
            break;
        }
    }

    private void RebuildGpuMesh()
    {
        BuildMesh();
        GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);
        GL.BufferData(BufferTarget.ArrayBuffer,meshData.Length*sizeof(float),meshData,BufferUsageHint.StaticDraw);
    }

    protected override void OnRenderFrame(FrameEventArgs args)
    {
        base.OnRenderFrame(args);
        GL.Clear(ClearBufferMask.ColorBufferBit|ClearBufferMask.DepthBufferBit);
        Vector3 target=camera+Forward();
        Matrix4 view=Matrix4.LookAt(camera,target,Vector3.UnitY);
        Matrix4 model=Matrix4.Identity;
        Matrix4 mvp=model*view*projection;
        GL.UseProgram(shader);
        GL.UniformMatrix4(GL.GetUniformLocation(shader,"uMVP"),true,ref mvp);
        GL.UniformMatrix4(GL.GetUniformLocation(shader,"uModel"),true,ref model);
        GL.Uniform3(GL.GetUniformLocation(shader,"uLightDir"),new Vector3(-.4f,-1f,-.25f));
        GL.Uniform1(GL.GetUniformLocation(shader,"uTime"),(float)elapsed);
        GL.BindVertexArray(vao);
        GL.DrawArrays(PrimitiveType.Triangles,0,vertexCount);
        if (SmokeTest && !smokeScreenshotTaken && elapsed >= 3.0)
        {
            smokeScreenshotTaken = true;
            CaptureSmokeFrame();
        }
        SwapBuffers();
        if (SmokeTest && smokeScreenshotTaken) Close();
    }

    private void WriteSmokeLog(string message)
    {
        string output = Environment.GetEnvironmentVariable("HYPERCRAFT_TEST_OUTPUT") ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(output);
        File.AppendAllText(Path.Combine(output, "HyperCraft-runtime.txt"), message + Environment.NewLine);
    }

    private void CaptureSmokeFrame()
    {
        try
        {
            byte[] pixels = new byte[width * height * 4];
            GL.ReadBuffer(ReadBufferMode.Back);
            GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
            GL.ReadPixels(0, 0, width, height, PixelFormat.Bgra, PixelType.UnsignedByte, pixels);

            string output = Environment.GetEnvironmentVariable("HYPERCRAFT_TEST_OUTPUT") ?? Environment.CurrentDirectory;
            Directory.CreateDirectory(output);
            string imagePath = Path.Combine(output, "HyperCraft-smoke.bmp");
            using (var stream = File.Create(imagePath))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((ushort)0x4D42);
                writer.Write(54 + pixels.Length);
                writer.Write(0);
                writer.Write(54);
                writer.Write(40);
                writer.Write(width);
                writer.Write(height);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(0);
                writer.Write(pixels.Length);
                writer.Write(2835);
                writer.Write(2835);
                writer.Write(0);
                writer.Write(0);
                writer.Write(pixels);
            }

            byte b0 = pixels[0], g0 = pixels[1], r0 = pixels[2];
            long changed = 0;
            var colors = new HashSet<int>();
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                if (Math.Abs(b - b0) + Math.Abs(g - g0) + Math.Abs(r - r0) > 24) changed++;
                if ((i / 4) % 17 == 0)
                    colors.Add((r << 16) | (g << 8) | b);
            }
            WriteSmokeLog($"OpenGL vendor: {GL.GetString(StringName.Vendor)}");
            WriteSmokeLog($"OpenGL renderer: {GL.GetString(StringName.Renderer)}");
            WriteSmokeLog($"OpenGL version: {GL.GetString(StringName.Version)}");
            WriteSmokeLog($"mesh_vertices: {vertexCount}");
            WriteSmokeLog($"frame_size: {width}x{height}");
            WriteSmokeLog($"non_background_pixels: {changed}");
            WriteSmokeLog($"sampled_unique_colors: {colors.Count}");
            WriteSmokeLog($"gl_error_after_capture: {GL.GetError()}");
            WriteSmokeLog($"screenshot: {imagePath}");
            if (changed < 10000 || colors.Count < 20 || vertexCount == 0)
            {
                WriteSmokeLog("VISUAL_TEST_FAILED: rendered frame is blank or the world mesh is missing.");
                Environment.ExitCode = 1;
            }
            else
            {
                WriteSmokeLog("VISUAL_TEST_PASSED: rendered world pixels detected.");
            }
        }
        catch (Exception ex)
        {
            WriteSmokeLog("SCREENSHOT_ERROR: " + ex);
            Environment.ExitCode = 1;
        }
    }

    private void ResizeProjection()
    {
        GL.Viewport(0,0,width,height);
        projection=Matrix4.CreatePerspectiveFieldOfView(MathHelper.DegreesToRadians(75f),width/(float)Math.Max(1,height),.08f,140f);
    }

    protected override void OnResize(ResizeEventArgs e)
    {
        base.OnResize(e);
        width=Math.Max(1,e.Width); height=Math.Max(1,e.Height);
        if (shader != 0) ResizeProjection();
    }

    protected override void OnUnload()
    {
        GL.DeleteBuffer(vbo); GL.DeleteVertexArray(vao); GL.DeleteProgram(shader);
        base.OnUnload();
    }
}
