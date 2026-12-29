# HyperCraft

A standalone Windows voxel sandbox built with C#, MonoGame WindowsDX, Direct3D 11 and custom HLSL shaders.

## Controls
- WASD: move
- Mouse: look
- Space / Left Ctrl: fly up / down
- Shift: move faster
- Left click: break a block
- Right click: place a block
- 1–6: select a block
- Mouse wheel: cycle selected block
- F: release / capture mouse
- F1: toggle HUD
- R: reset viewpoint
- Esc: quit

## Rendering
- Native Direct3D 11 renderer with an embedded HLSL effect.
- Procedural pixel-art block atlas, texture UVs and alpha-cutout grass/flowers.
- 16×16 chunk meshes with view-frustum culling.
- Heightfield-based directional terrain shadows and vertex ambient occlusion.
- Snowy alpine peaks, forest, lake, material variation, animated water and atmospheric fog.

## Build
Requires .NET 8 SDK and the MonoGame effect compiler.

```powershell
dotnet tool install --global dotnet-mgfxc --version 3.8.6.1
mgfxc Assets/World.fx Assets/World.mgfxo /Profile:DirectX_11
dotnet publish HyperCraft.csproj -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true
```

GitHub Actions builds and smoke-tests the self-contained Windows x64 EXE.
