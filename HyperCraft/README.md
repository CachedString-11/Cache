# HyperCraft

A Windows voxel sandbox built with C#, MonoGame WindowsDX, Direct3D 11, and custom HLSL shaders. The world is generated locally and can be edited and saved.

## Controls

- WASD: move
- Mouse: look
- Shift: run / sprint
- F: capture or release the mouse
- F1: toggle HUD
- F2: cycle sunrise, sunset, day, and night lighting
- F3: toggle walk mode / free-flight build mode
- F5: save the current world
- F9: reload the last saved world
- Space: jump in walk mode; fly upward in build mode
- Left Ctrl: fly downward in build mode
- Left click: break a block
- Right click: place a block
- 1–6: select a block
- Mouse wheel: cycle selected block
- R: reset viewpoint
- Esc: save unsaved changes and quit

World saves are stored in:
`%LOCALAPPDATA%\HyperCraft\World01.hcw`

## Rendering

- Direct3D 11 HLSL renderer.
- Procedural pixel-art block atlas, textured UVs, and alpha-cutout vegetation.
- 16×16 chunk meshes with view-frustum culling.
- 2048×2048 shadow map with filtered PCF and depth bias.
- Ambient occlusion, directional sunlight, four lighting presets, sky gradients, clouds, and reflective water.
- Snowy alpine peaks, forests with spruce/birch/oak variation, lake, river, reeds, dock, boardwalk, rowboat, and lakeside cabin.

## Build

Requires .NET 8 SDK and the MonoGame effect compiler.

```powershell
dotnet tool install --global dotnet-mgfxc --version 3.8.6.1
mgfxc Assets/World.fx Assets/World.mgfxo /Profile:DirectX_11
dotnet publish HyperCraft.csproj -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true
```

GitHub Actions builds and smoke-tests the self-contained Windows x64 executable, including a Direct3D frame capture.
