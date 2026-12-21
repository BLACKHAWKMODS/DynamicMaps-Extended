param(
    [Parameter(Mandatory = $true)]
    [string]$SptRoot,
    [switch]$AsBuildStep
)

$ErrorActionPreference = 'Stop'
$SourceRoot = Split-Path -Parent $PSScriptRoot
$ReleaseRoot = Join-Path $SourceRoot 'artifacts\release'
$BaseStageRoot = Join-Path $ReleaseRoot 'DynamicMaps-Extended'
$FullStageRoot = Join-Path $ReleaseRoot 'DynamicMaps-Extended-FULL'
$OutputZip = Join-Path $ReleaseRoot 'DynamicMaps-Extended-2.5.2-GUID-TEST-SPT4.1.6-4.1.7.zip'
$ExitCode = 0

function Get-Sha256Hex([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return ([BitConverter]::ToString($sha.ComputeHash($Bytes))).Replace('-', '').ToLowerInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function Get-SafeRelativePath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { throw 'An empty asset path was found.' }
    $normalized = $Path.Replace('\', '/')
    if ($normalized.StartsWith('/') -or $normalized -match '^[A-Za-z]:' -or
        ($normalized -split '/') -contains '..') {
        throw "Unsafe asset path: $Path"
    }
    return $normalized
}

function Get-SafeId([string]$Value) {
    $builder = New-Object System.Text.StringBuilder
    foreach ($character in $Value.ToCharArray()) {
        if ([char]::IsLetterOrDigit($character) -or $character -eq '.' -or $character -eq '-') {
            [void]$builder.Append($character)
        }
        else {
            [void]$builder.Append('_')
        }
    }
    return ([regex]::Replace($builder.ToString(), '_+', '_')).Trim('_')
}

function Get-AssetSignature($Entry, $Structure) {
    $pack = $Entry.pack
    $preview = $Entry.preview
    $warmPath = ''
    $warmWidth = 0
    $warmHeight = 0
    if ($null -ne $Entry.warm) {
        $warmPath = [string]$Entry.warm.outputPath
        $warmWidth = [string]$Entry.warm.width
        $warmHeight = [string]$Entry.warm.height
    }

    $fields = @(
        'builtin-installer-v4-seam-free-preview',
        [string]$Structure.pinnedMetadataCommit,
        [string]$Entry.id,
        [string]$Entry.map,
        [string]$Entry.layer,
        [string]$Entry.tilePathTemplate,
        [string]$Entry.zoom,
        [string]$Entry.validTileCount,
        [string]$pack.outputPath,
        [string]$pack.fullWidth,
        [string]$pack.fullHeight,
        [string]$pack.tileSize,
        [string]$pack.columns,
        [string]$pack.rows,
        [string]$pack.origin[0],
        [string]$pack.origin[1],
        [string]$pack.records,
        [string]$pack.presentRecords,
        [string]$preview.outputPath,
        [string]$preview.width,
        [string]$preview.height,
        $warmPath,
        [string]$warmWidth,
        [string]$warmHeight
    )
    $payload = [Text.Encoding]::UTF8.GetBytes([string]::Join('|', [string[]]$fields))
    return Get-Sha256Hex $payload
}

function Assert-Png([string]$Path, $Spec) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $header = New-Object byte[] 24
        if ($stream.Read($header, 0, 24) -ne 24) { throw "Truncated PNG: $Path" }
        $magic = [byte[]](137,80,78,71,13,10,26,10)
        for ($i = 0; $i -lt 8; $i++) {
            if ($header[$i] -ne $magic[$i]) { throw "Invalid PNG signature: $Path" }
        }
        if ([Text.Encoding]::ASCII.GetString($header, 12, 4) -ne 'IHDR') {
            throw "Invalid PNG IHDR: $Path"
        }
        $width = [uint32](([uint64]$header[16] * 16777216) + ([uint64]$header[17] * 65536) +
            ([uint64]$header[18] * 256) + [uint64]$header[19])
        $height = [uint32](([uint64]$header[20] * 16777216) + ([uint64]$header[21] * 65536) +
            ([uint64]$header[22] * 256) + [uint64]$header[23])
        if ($width -ne [uint32]$Spec.width -or $height -ne [uint32]$Spec.height) {
            throw "PNG dimensions do not match the manifest: $Path ($width x $height)"
        }
    }
    finally {
        $stream.Dispose()
    }
}

function Assert-TilePack([string]$Path, $Spec) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = New-Object System.IO.BinaryReader -ArgumentList $stream
    try {
        $magic = [Text.Encoding]::ASCII.GetString($reader.ReadBytes(8))
        if ($magic -ne 'NVTILES2') { throw "Invalid NVTILES2 tile pack: $Path" }

        $width = $reader.ReadUInt32()
        $height = $reader.ReadUInt32()
        $tileSize = $reader.ReadUInt32()
        $columns = $reader.ReadUInt32()
        $rows = $reader.ReadUInt32()
        $originX = $reader.ReadInt32()
        $originY = $reader.ReadInt32()
        $records = $reader.ReadUInt32()

        $expected = @(
            [uint32]$Spec.fullWidth, [uint32]$Spec.fullHeight, [uint32]$Spec.tileSize,
            [uint32]$Spec.columns, [uint32]$Spec.rows, [int]$Spec.origin[0],
            [int]$Spec.origin[1], [uint32]$Spec.records
        )
        $actual = @($width, $height, $tileSize, $columns, $rows, $originX, $originY, $records)
        if ([string]::Join('|', [string[]]$expected) -ne [string]::Join('|', [string[]]$actual)) {
            throw "Tile-pack layout does not match the manifest: $Path"
        }

        $payloadStart = [long]40 + ([long]$records * [long]8)
        if ($payloadStart -gt $stream.Length) { throw "Truncated tile-pack index: $Path" }

        $present = 0
        for ([long]$i = 0; $i -lt [long]$records; $i++) {
            $offset = [long]$reader.ReadUInt32()
            $length = [long]$reader.ReadUInt32()
            if ($length -eq 0) { continue }
            $present++
            if ($length -gt 4194304 -or $offset -lt $payloadStart -or
                ($offset + $length) -gt $stream.Length) {
                throw "Invalid tile payload range in: $Path"
            }
        }
        if ($present -ne [int]$Spec.presentRecords) {
            throw "Tile-pack record count mismatch in $Path ($present/$($Spec.presentRecords))."
        }
    }
    finally {
        $reader.Dispose()
        $stream.Dispose()
    }
}

function Copy-VerifiedFile([string]$Source, [string]$Destination) {
    if (-not (Test-Path -LiteralPath $Source -PathType Leaf)) {
        throw "Prepared artwork file is missing: $Source"
    }
    $parent = Split-Path -Parent $Destination
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
}

try {
    Write-Host '============================================================='
    Write-Host ' DynamicMaps Extended 2.5.2 - COMPLETE OFFLINE BUNDLE'
    Write-Host ' PowerShell 5.1 - no Python or extra installation required'
    Write-Host '============================================================='
    Write-Host ''

    $SptRoot = [IO.Path]::GetFullPath($SptRoot.Trim('"'))
    if (-not (Test-Path -LiteralPath $SptRoot -PathType Container)) {
        throw "SPT folder does not exist: $SptRoot"
    }
    if (-not (Test-Path -LiteralPath $BaseStageRoot -PathType Container)) {
        throw "Base build folder is missing. Run build.ps1 first: $BaseStageRoot"
    }

    $pluginsRoot = Join-Path $SptRoot 'BepInEx\plugins'
    $sourcePluginRoot = Join-Path $pluginsRoot 'DynamicMaps-Extended'
    if (-not (Test-Path -LiteralPath $sourcePluginRoot -PathType Container)) {
        throw "Prepared DynamicMaps-Extended plugin folder was not found: $sourcePluginRoot"
    }

    $dynamicMapsDll = Get-ChildItem -LiteralPath $pluginsRoot -Filter 'DynamicMaps.dll' -File -Recurse |
        Select-Object -First 1
    if (-not $dynamicMapsDll) { throw "DynamicMaps.dll was not found under: $pluginsRoot" }

    $pluginsRootFull = [IO.Path]::GetFullPath($pluginsRoot).TrimEnd([char[]]@([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar))
    $dynamicMapsRootFull = [IO.Path]::GetFullPath($dynamicMapsDll.Directory.FullName)
    $pluginsPrefix = $pluginsRootFull + [IO.Path]::DirectorySeparatorChar
    if (-not $dynamicMapsRootFull.StartsWith($pluginsPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "DynamicMaps plugin folder is outside BepInEx/plugins: $dynamicMapsRootFull"
    }
    $dynamicMapsRelative = $dynamicMapsRootFull.Substring($pluginsPrefix.Length)

    $basePluginRoot = Join-Path $BaseStageRoot 'BepInEx\plugins\DynamicMaps-Extended'
    $manifestPath = Join-Path $basePluginRoot 'Assets\DMEXT-ASSET-MANIFEST-v2.0.0.json'
    $structurePath = Join-Path $basePluginRoot 'Assets\DMEXT-UPSTREAM-STRUCTURE-v2.0.0.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw "Asset manifest is missing: $manifestPath" }
    if (-not (Test-Path -LiteralPath $structurePath -PathType Leaf)) { throw "Structure lock is missing: $structurePath" }

    $manifestBytes = [IO.File]::ReadAllBytes($manifestPath)
    $structureBytes = [IO.File]::ReadAllBytes($structurePath)
    $manifest = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    $structure = [IO.File]::ReadAllText($structurePath) | ConvertFrom-Json
    $assets = @($manifest.assets)
    if ($assets.Count -ne 42) { throw "Expected 42 prepared raster layers; manifest contains $($assets.Count)." }

    # Validate the exact metadata readiness marker used by the existing Python bundler.
    $metadataBuffer = New-Object 'System.Collections.Generic.List[byte]'
    foreach ($item in @(
        @{ Name = 'DMEXT-ASSET-MANIFEST-v2.0.0.json'; Bytes = $manifestBytes },
        @{ Name = 'DMEXT-UPSTREAM-STRUCTURE-v2.0.0.json'; Bytes = $structureBytes }
    )) {
        $metadataBuffer.AddRange([Text.Encoding]::UTF8.GetBytes($item.Name))
        $metadataBuffer.Add(0)
        $metadataBuffer.AddRange([byte[]]$item.Bytes)
        $metadataBuffer.Add(0)
    }
    $metadataHash = Get-Sha256Hex ($metadataBuffer.ToArray())
    $stateRoot = Join-Path $sourcePluginRoot 'AssetCache\State'
    $globalMarker = Join-Path $stateRoot ($manifest.assetSet + '.ready')
    if (-not (Test-Path -LiteralPath $globalMarker -PathType Leaf)) {
        throw "Prepared artwork readiness marker is missing: $globalMarker"
    }
    $globalValue = ([IO.File]::ReadAllText($globalMarker)).Trim().ToLowerInvariant()
    if ($globalValue -ne $metadataHash) {
        throw 'Prepared artwork metadata marker does not match the base build manifest.'
    }

    Write-Host 'Validated artwork metadata marker.' -ForegroundColor Green

    $previewSources = @{}
    $packSources = @{}
    $previewCount = 0
    $warmCount = 0
    $packCount = 0

    foreach ($asset in $assets) {
        $safeId = Get-SafeId ([string]$asset.id)
        $markerPath = Join-Path $stateRoot ($safeId + '.ready')
        if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) {
            throw "Per-layer readiness marker is missing: $markerPath"
        }
        $markerLines = [IO.File]::ReadAllLines($markerPath, [Text.Encoding]::UTF8)
        if ($markerLines.Count -eq 0 -or $markerLines[0].Trim().ToLowerInvariant() -ne (Get-AssetSignature $asset $structure)) {
            throw "Stale or invalid prepared artwork marker: $($asset.id)"
        }

        $packRelative = Get-SafeRelativePath ([string]$asset.pack.outputPath)
        $packSource = Join-Path (Join-Path $sourcePluginRoot 'AssetCache\Packs') ($packRelative.Replace('/', '\'))
        Assert-TilePack $packSource $asset.pack
        $packSources[[string]$asset.id] = $packSource
        $packDestination = Join-Path (Join-Path $FullStageRoot 'BepInEx\plugins\DynamicMaps-Extended\AssetCache\Packs') ($packRelative.Replace('/', '\'))
        $packCount = $packCount + 1

        $previewRelative = Get-SafeRelativePath ([string]$asset.preview.outputPath)
        $previewSource = Join-Path $sourcePluginRoot ($previewRelative.Replace('/', '\'))
        Assert-Png $previewSource $asset.preview
        $previewSources[$previewRelative.ToLowerInvariant()] = $previewSource
        $previewCount = $previewCount + 1

        if ($null -ne $asset.warm) {
            $warmRelative = Get-SafeRelativePath ([string]$asset.warm.outputPath)
            $warmSource = Join-Path $sourcePluginRoot ($warmRelative.Replace('/', '\'))
            Assert-Png $warmSource $asset.warm
            $warmCount++
        }
    }

    if ($previewCount -ne 42 -or $packCount -ne 42 -or $warmCount -ne 10) {
        throw "Unexpected prepared artwork totals: previews=$previewCount, packs=$packCount, warm=$warmCount."
    }
    Write-Host 'Validated all 42 previews, 42 tile packs and 10 warm atlases.' -ForegroundColor Green

    # Start with the successful base stage, leaving it untouched.
    if (Test-Path -LiteralPath $FullStageRoot) {
        Remove-Item -LiteralPath $FullStageRoot -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $FullStageRoot | Out-Null
    Get-ChildItem -LiteralPath $BaseStageRoot -Force | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $FullStageRoot -Recurse -Force
    }

    $fullPluginRoot = Join-Path $FullStageRoot 'BepInEx\plugins\DynamicMaps-Extended'
    foreach ($asset in $assets) {
        $packRelative = (Get-SafeRelativePath ([string]$asset.pack.outputPath)).Replace('/', '\')
        $packSource = $packSources[[string]$asset.id]
        $packDestination = Join-Path (Join-Path $fullPluginRoot 'AssetCache\Packs') $packRelative
        Copy-VerifiedFile $packSource $packDestination

        $previewRelative = (Get-SafeRelativePath ([string]$asset.preview.outputPath)).Replace('/', '\')
        $previewSource = $previewSources[$previewRelative.Replace('\','/').ToLowerInvariant()]
        $previewDestination = Join-Path $fullPluginRoot $previewRelative
        Copy-VerifiedFile $previewSource $previewDestination

        if ($null -ne $asset.warm) {
            $warmRelative = (Get-SafeRelativePath ([string]$asset.warm.outputPath)).Replace('/', '\')
            $warmSource = Join-Path $sourcePluginRoot $warmRelative
            Copy-VerifiedFile $warmSource (Join-Path $fullPluginRoot $warmRelative)
        }

        $safeId = Get-SafeId ([string]$asset.id)
        Copy-VerifiedFile (Join-Path $stateRoot ($safeId + '.ready')) (Join-Path $fullPluginRoot ('AssetCache\State\' + $safeId + '.ready'))
    }
    Copy-VerifiedFile $globalMarker (Join-Path $fullPluginRoot ('AssetCache\State\' + $manifest.assetSet + '.ready'))

    # Mirror generated preview PNGs into DynamicMaps addons; reuse central tile packs.
    $addonRoot = Join-Path (Join-Path (Join-Path $FullStageRoot 'BepInEx\plugins') $dynamicMapsRelative) 'Addons\DynamicMapsExtended'
    if (-not (Test-Path -LiteralPath $addonRoot -PathType Container)) {
        throw "Staged DynamicMaps addon folder is missing: $addonRoot"
    }

    $manifestPreviewLookup = @{}
    foreach ($asset in $assets) {
        $key = (Get-SafeRelativePath ([string]$asset.preview.outputPath)).ToLowerInvariant()
        $manifestPreviewLookup[$key] = $asset
    }

    $addonDefinitions = @(Get-ChildItem -LiteralPath $addonRoot -Filter '*.jsonc' -File -Recurse)
    if ($addonDefinitions.Count -ne 5) {
        throw "Expected five staged native addon map definitions; found $($addonDefinitions.Count)."
    }

    $addonPreviewCount = 0
    foreach ($definitionFile in $addonDefinitions) {
        $addonRootFull = [IO.Path]::GetFullPath($addonRoot).TrimEnd([char[]]@([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar))
        $relativeDefinition = $definitionFile.FullName.Substring($addonRootFull.Length).TrimStart([char[]]@([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar))
        $parts = $relativeDefinition -split '[\\/]'
        if ($parts.Count -lt 2) { throw "Unexpected addon definition path: $relativeDefinition" }
        $mapFolder = $parts[0]

        $definition = [IO.File]::ReadAllText($definitionFile.FullName) | ConvertFrom-Json
        foreach ($layerProperty in $definition.Layers.PSObject.Properties) {
            $imagePath = ([string]$layerProperty.Value.ImagePath).Replace('\', '/')
            if ([string]::IsNullOrWhiteSpace($imagePath) -or $imagePath.StartsWith('DMROOT/', [StringComparison]::OrdinalIgnoreCase)) {
                continue
            }
            $imageRelative = Get-SafeRelativePath $imagePath
            $manifestKey = ('Maps/' + $mapFolder + '/' + $imageRelative).ToLowerInvariant()
            if (-not $manifestPreviewLookup.ContainsKey($manifestKey)) {
                continue
            }

            $entry = $manifestPreviewLookup[$manifestKey]
            $previewRelative = (Get-SafeRelativePath ([string]$entry.preview.outputPath)).Replace('/', '\')
            $packRelative = (Get-SafeRelativePath ([string]$entry.pack.outputPath)).Replace('/', '\')
            $expectedPackRelative = [IO.Path]::ChangeExtension($previewRelative, '.tiles')
            if (-not [string]::Equals($packRelative, $expectedPackRelative, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Preview and tile-pack paths do not match for addon layer: $manifestKey"
            }

            $sourcePreview = $previewSources[$previewRelative.Replace('\','/').ToLowerInvariant()]
            $addonImage = Join-Path (Join-Path $addonRoot $mapFolder) $imageRelative.Replace('/', '\')

            # The verified high-resolution pack was already copied once into
            # DynamicMaps-Extended/AssetCache/Packs. The runtime resolves this addon
            # preview back to that shared pack, so do not duplicate the large .tiles file.
            $sharedPack = Join-Path (Join-Path $fullPluginRoot 'AssetCache\Packs') $packRelative
            if (-not (Test-Path -LiteralPath $sharedPack -PathType Leaf)) {
                throw "Shared high-resolution tile pack is missing for addon layer: $manifestKey"
            }

            Copy-VerifiedFile $sourcePreview $addonImage
            $addonPreviewCount++
        }
    }

    if ($addonPreviewCount -ne 25) {
        throw "Expected 25 generated native addon previews; packaged $addonPreviewCount."
    }
    Write-Host "Mirrored $addonPreviewCount native addon previews; reused shared tile packs without duplicates." -ForegroundColor Green

    $report = @'
DynamicMaps Extended 2.5.2 - COMPLETE INSTALLATION

Includes the release DLL, all 42 prepared raster layers, 10 warm atlases, readiness records and native DynamicMaps addon artwork. Shared high-resolution tile packs are stored only once.
Requires DynamicMaps 1.3.1+, MapVariants and applicable map mods.
Exit SPT and extract into the SPT root, allowing overwrite.
Keep Maps, Assets and AssetCache together with the DLL. Keep Addons/DynamicMapsExtended inside the DynamicMaps plugin folder.
No runtime downloader or map generation is included.
Re-extract this complete ZIP to repair missing artwork.
Third-party artwork terms and attribution remain applicable.
'@
    [IO.File]::WriteAllText((Join-Path $fullPluginRoot 'BUNDLE-README.txt'), $report, (New-Object System.Text.UTF8Encoding($false)))

    if (Test-Path -LiteralPath $OutputZip -PathType Leaf) {
        Remove-Item -LiteralPath $OutputZip -Force
    }
    if (-not (Test-Path -LiteralPath $ReleaseRoot -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $ReleaseRoot | Out-Null
    }

    Write-Host ''
    Write-Host 'Creating complete installation ZIP...' -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $FullStageRoot '*') -DestinationPath $OutputZip -CompressionLevel Fastest -Force

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($OutputZip)
    try {
        $entryNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach ($item in $archive.Entries) { [void]$entryNames.Add($item.FullName.Replace('\','/')) }

        foreach ($asset in $assets) {
            $preview = 'BepInEx/plugins/DynamicMaps-Extended/' + (Get-SafeRelativePath ([string]$asset.preview.outputPath))
            $pack = 'BepInEx/plugins/DynamicMaps-Extended/AssetCache/Packs/' + (Get-SafeRelativePath ([string]$asset.pack.outputPath))
            if (-not $entryNames.Contains($preview) -or -not $entryNames.Contains($pack)) {
                throw "ZIP is missing prepared artwork: $($asset.id)"
            }
        }
        if (-not $entryNames.Contains('BepInEx/plugins/DynamicMaps-Extended/BUNDLE-README.txt')) {
            throw 'Complete ZIP is missing BUNDLE-README.txt.'
        }
    }
    finally {
        $archive.Dispose()
    }

    $hash = (Get-FileHash -LiteralPath $OutputZip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText(($OutputZip + '.sha256.txt'), $hash + '  ' + [IO.Path]::GetFileName($OutputZip) + [Environment]::NewLine, [Text.Encoding]::ASCII)

    Write-Host ''
    Write-Host 'BUNDLE COMPLETE' -ForegroundColor Green
    Write-Host "Complete ZIP: $OutputZip"
    Write-Host "Staged complete folder: $FullStageRoot"
    Write-Host "SHA-256: $hash"
}
catch {
    $ExitCode = 1
    Write-Host ''
    Write-Host 'BUNDLE FAILED' -ForegroundColor Red
    Write-Host $_.Exception.Message -ForegroundColor Red
}
if ($AsBuildStep) {
    return ($ExitCode -eq 0)
}
exit $ExitCode
