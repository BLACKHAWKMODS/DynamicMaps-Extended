# Complete map packaging

The complete ZIP contains the addon, all 42 prepared raster packs, 42 previews, 10 warm atlases and 43 provenance/readiness records. Original DynamicMaps and MapVariants remain separate dependencies.

Run the complete build with Windows PowerShell 5.1 (no Python installation required):

```powershell
.\build.ps1 -SptRoot "C:\SPT 4.1"
```

This single command compiles the plugin, stages the base package, then invokes the same offline artwork bundler automatically. The bundler reads prepared artwork from `C:\SPT 4.1\BepInEx\plugins\DynamicMaps-Extended`, leaves the base build untouched, and writes the complete ZIP and SHA-256 file under `artifacts\release`. You do not need to run `tools\bundle-maps.ps1` separately; it remains available for manual re-bundling after a successful base build.

The PowerShell bundler reads metadata from the base build and validates the global readiness marker, all 42 per-layer signatures, each NVTILES2 pack layout/index and all PNG dimensions. It copies the verified files into a separate complete staging folder, mirrors only the required preview PNGs into the native addon folders, reuses the central tile packs, creates the ZIP and SHA-256 sidecar, and checks that every expected preview and pack is present in the archive. The source installation and base staging folder are left unchanged.

The base build may defer PNGs that are explicitly listed as generated runtime previews. During complete bundling, each manifest-backed preview referenced by a native DynamicMaps addon MapDef is copied into that addon's map folder. The addon reuses the already-packaged tile pack under `AssetCache/Packs`, so large `.tiles` files are not duplicated. Static addon artwork is still required in the base ZIP; only generated manifest previews are deferred.

The DLL does not download or generate artwork and has no repair downloader. Missing artwork requires re-extracting the complete ZIP. A base package is a developer intermediate, not a complete installation.

Frozen v2.0.0 manifest filenames and readiness signatures remain unchanged to preserve the verified artwork set. High-resolution content and world alignment are not altered by packaging.

No GitHub upload is performed. Third-party artwork retains its attribution and applicable upstream terms.
