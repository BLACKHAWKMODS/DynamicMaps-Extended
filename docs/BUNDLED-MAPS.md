# Complete map packaging

The complete ZIP contains the addon, all 42 prepared raster packs, 42 previews, 10 warm atlases and 43 provenance/readiness records. Original DynamicMaps and MapVariants remain separate dependencies.

Build the base package with `build.ps1`, then create the complete ZIP using Windows PowerShell 5.1 (no Python installation required):

```powershell
.\tools\bundle-maps.ps1 -SptRoot "C:\SPT 4.1"
```

The script reads prepared artwork from `C:\SPT 4.1\BepInEx\plugins\DynamicMaps-Extended`, leaves the base build untouched, and writes the complete ZIP and SHA-256 file under `artifacts\release`.

The bundler uses metadata from the base ZIP. It verifies the prepared cache's metadata hash, per-layer signature, NVTILES2 index/layout and image dimensions, then checks all ZIP CRCs and writes a SHA-256 sidecar. Source files are read only. ZIP64 is supported; staging files, logs and unrelated cache files are excluded.

The base build may defer PNGs that are explicitly listed as generated runtime previews. During complete bundling, each manifest-backed preview referenced by a native DynamicMaps addon MapDef is copied into that addon's map folder, together with its verified sibling `.tiles` pack. Static addon artwork is still required in the base ZIP; only generated manifest previews are deferred.

The DLL does not download or generate artwork and has no repair downloader. Missing artwork requires re-extracting the complete ZIP. A base package is a developer intermediate, not a complete installation.

Frozen v2.0.0 manifest filenames and readiness signatures remain unchanged to preserve the verified artwork set. High-resolution content and world alignment are not altered by packaging.

No GitHub upload is performed. Third-party artwork retains its attribution and applicable upstream terms.
