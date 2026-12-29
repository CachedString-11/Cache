# HyperCraft

A standalone Windows voxel sandbox built with C# and OpenTK.

## Controls
- WASD: move
- Mouse: look
- Space / Left Ctrl: fly up / down
- Shift: move faster
- Left click: break a block
- Right click: place the selected block
- 1–6: select a block
- F: release / capture mouse
- R: reset position
- Esc: quit

## Build
Requires .NET 8 SDK.

```powershell
dotnet publish HyperCraft.csproj -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true
```

The Windows GitHub Actions workflow builds a self-contained single-file executable and uploads it as a downloadable artifact.

This is an original voxel sandbox prototype, not a copy of Minecraft assets or code.
