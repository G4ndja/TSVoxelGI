param(
    [switch]$RebuildShader,
    [switch]$SkipGale
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$Root = $PSScriptRoot
$ModName = 'TSVoxelGIprototipe'
$Csproj = Join-Path $Root "$ModName.csproj"
$ManifestPath = Join-Path $Root 'package\manifest.json'
$PluginCs = Join-Path $Root 'src\GiPlugin.cs'
$BundleOut = Join-Path $Root 'shader\tsvoxelgi.bundle'

# 1. Verify version single-source
[xml]$projXml = Get-Content -LiteralPath $Csproj -Raw
$Version = $projXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$pluginText = Get-Content -LiteralPath $PluginCs -Raw -Encoding UTF8
if ($pluginText -notmatch 'PluginVersion\s*=\s*"([^"]+)"') { throw 'Could not parse PluginVersion.' }
$pluginVer = $Matches[1]
if ($Version -ne $manifest.version_number -or $Version -ne $pluginVer) {
    throw "Version mismatch: csproj=$Version, manifest=$($manifest.version_number), plugin=$pluginVer"
}
Write-Host "Building $ModName v$Version..." -ForegroundColor Cyan

# 2. Build shader AssetBundle if missing, stale, or requested
$shaderSources = @(
    (Join-Path $Root 'shader\TSVoxelGICommon.hlsl'),
    (Join-Path $Root 'shader\TSVoxelGIVoxel.compute'),
    (Join-Path $Root 'shader\TSVoxelGIDDGI.compute'),
    (Join-Path $Root 'shader\TSVoxelGI.shader'),
    (Join-Path $Root 'shader\BuildVoxelGiShader.cs'),
    (Join-Path $Root 'src\GiMath.cs'),
    (Join-Path $Root 'tests\VoxelRegression.cs')
)
$shaderStale = -not (Test-Path -LiteralPath $BundleOut)
if (-not $shaderStale) {
    $bundleTime = (Get-Item -LiteralPath $BundleOut).LastWriteTimeUtc
    foreach ($src in $shaderSources) {
        if ((Test-Path -LiteralPath $src) -and ((Get-Item -LiteralPath $src).LastWriteTimeUtc -gt $bundleTime)) {
            $shaderStale = $true
            break
        }
    }
}

if ($RebuildShader -or $shaderStale) {
    $unityDirs = Get-ChildItem 'C:\Program Files\Unity\Hub\Editor' -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like '2021.3.*' } |
        Sort-Object Name -Descending

    $unityExe = $null
    $playerDll = Join-Path "${env:ProgramFiles(x86)}" 'Steam\steamapps\common\TaleSpire\UnityPlayer.dll'
    if (Test-Path -LiteralPath $playerDll) {
        $fileVer = (Get-Item -LiteralPath $playerDll).VersionInfo.FileVersion
        if ($fileVer -match '^(\d+\.\d+\.\d+)') {
            $exactPrefix = $Matches[1]
            $unityExe = $unityDirs |
                Where-Object { $_.Name -like "$exactPrefix*" } |
                ForEach-Object { Join-Path $_.FullName 'Editor\Unity.exe' } |
                Where-Object { Test-Path $_ } |
                Select-Object -First 1
        }
    }
    if (-not $unityExe) {
        $unityExe = $unityDirs |
            ForEach-Object { Join-Path $_.FullName 'Editor\Unity.exe' } |
            Where-Object { Test-Path $_ } |
            Select-Object -First 1
    }
    if (-not $unityExe) { throw 'Unity 2021.3.x Editor not found in Unity Hub.' }

    $tmpRoot = [IO.Path]::GetFullPath((Join-Path $Root 'obj'))
    $tmpProj = Join-Path $tmpRoot ("ShaderBuild-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path "$tmpProj/Assets/Editor","$tmpProj/Packages","$tmpProj/ProjectSettings" -Force | Out-Null
    '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0","com.unity.modules.physics":"1.0.0"}}' |
        Set-Content -LiteralPath "$tmpProj/Packages/manifest.json" -Encoding ASCII
    'm_EditorVersion: 2021.3.28f1' | Set-Content -LiteralPath "$tmpProj/ProjectSettings/ProjectVersion.txt" -Encoding ASCII
    Copy-Item -LiteralPath "$Root/src/GiMath.cs" -Destination "$tmpProj/Assets/Editor"
    Copy-Item -LiteralPath "$Root/tests/VoxelRegression.cs" -Destination "$tmpProj/Assets/Editor"
    Copy-Item (Join-Path $Root 'shader\TSVoxelGICommon.hlsl') (Join-Path $tmpProj 'Assets\TSVoxelGICommon.hlsl')
    Copy-Item (Join-Path $Root 'shader\TSVoxelGIVoxel.compute') (Join-Path $tmpProj 'Assets\TSVoxelGIVoxel.compute')
    Copy-Item (Join-Path $Root 'shader\TSVoxelGIDDGI.compute') (Join-Path $tmpProj 'Assets\TSVoxelGIDDGI.compute')
    Copy-Item (Join-Path $Root 'shader\TSVoxelGI.shader') (Join-Path $tmpProj 'Assets\TSVoxelGI.shader')
    Copy-Item (Join-Path $Root 'shader\BuildVoxelGiShader.cs') (Join-Path $tmpProj 'Assets\Editor\BuildVoxelGiShader.cs')

    $logFile = Join-Path $tmpProj 'unity-build.log'
    Write-Host "Compiling shader AssetBundle with $unityExe..." -ForegroundColor Yellow
    $p = Start-Process -FilePath $unityExe -ArgumentList @(
        '-batchmode', '-force-d3d11', '-quit',
        '-projectPath', "`"$tmpProj`"",
        '-executeMethod', 'VoxelRegression.BuildAndRun',
        '-logFile', "`"$logFile`""
    ) -WindowStyle Hidden -PassThru
    $p.WaitForExit()

    $builtBundle = Join-Path $tmpProj 'Build\tsvoxelgi.bundle'
    if ($p.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $builtBundle)) {
        if (Test-Path -LiteralPath $logFile) {
            Get-Content -LiteralPath $logFile -Tail 60 | Write-Host
        }
        throw "Unity shader bundle build failed (exit code $($p.ExitCode))."
    }
    $proof = Select-String -LiteralPath $logFile -Pattern '^REGRESS PASSED'
    if (!$proof -or (Select-String -LiteralPath $logFile -Pattern 'Shader error|error CS|^Compute shader .*not set|Kernel at index .* is invalid|CommandBuffer: temporary render texture .*not found' -Quiet)) {
        throw "Shader or regression test failure. See $logFile"
    }
    Select-String -LiteralPath $logFile -Pattern '^REGRESS ' | ForEach-Object { Write-Host $_.Line }
    Copy-Item -LiteralPath $builtBundle -Destination $BundleOut -Force
    $resolvedProject = (Resolve-Path -LiteralPath $tmpProj).Path
    if ((Split-Path -Parent $resolvedProject) -ne $tmpRoot -or (Split-Path -Leaf $resolvedProject) -notmatch '^ShaderBuild-[a-f0-9]{32}$') {
        throw 'Unexpected shader build directory.'
    }
    Remove-Item -LiteralPath $resolvedProject -Recurse -Force
    Write-Host "Shader bundle built: $BundleOut" -ForegroundColor Green
}

# 3. Build Release DLL
dotnet build $Csproj -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed.' }
$BuiltDll = Join-Path $Root "bin\Release\netstandard2.1\$ModName.dll"
if (-not (Test-Path -LiteralPath $BuiltDll)) { throw "Built DLL not found: $BuiltDll" }

# 4. Package ZIP
$DistDir = Join-Path $Root 'dist'
New-Item -ItemType Directory -Path $DistDir -Force | Out-Null
$ZipPath = Join-Path $DistDir "$ModName-$Version.zip"
if (Test-Path -LiteralPath $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }

$IconPath = Join-Path $Root 'package\icon.png'

$zip = [System.IO.Compression.ZipFile]::Open($ZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $ManifestPath, 'manifest.json') | Out-Null
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $Root 'README.md'), 'README.md') | Out-Null
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $Root 'LICENSE'), 'LICENSE') | Out-Null
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $Root 'THIRD-PARTY-NOTICES.md'), 'THIRD-PARTY-NOTICES.md') | Out-Null
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $Root 'CHANGELOG.md'), 'CHANGELOG.md') | Out-Null
    if (Test-Path -LiteralPath $IconPath) {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $IconPath, 'icon.png') | Out-Null
    }
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $BuiltDll, "plugins/$ModName.dll") | Out-Null
}
finally {
    $zip.Dispose()
}
Write-Host "Packaged: $ZipPath" -ForegroundColor Green

# 5. Auto-install into Gale ModDevMain
if (-not $SkipGale) {
    $GameSlug = 'talespire'
    $ProfileName = 'ModDevMain'
    $GaleExe = 'C:\Program Files\Gale\gale.exe'
    $GaleProfileDir = Join-Path $env:APPDATA "com.kesomannen.gale\talespire\profiles\$ProfileName"
    $GalePluginsDir = Join-Path $GaleProfileDir 'BepInEx\plugins'

    if (Get-Process -Name TaleSpire -ErrorAction SilentlyContinue) {
        throw 'TaleSpire is running. Close it before importing the ZIP.'
    }
    $LegacyDir = Join-Path $GalePluginsDir "LocalDev-$ModName"
    if (Test-Path -LiteralPath $LegacyDir) {
        $legacy = Get-Item -LiteralPath $LegacyDir -Force
        if (!$legacy.PSIsContainer -or $legacy.Parent.FullName -ne (Resolve-Path -LiteralPath $GalePluginsDir).Path -or
            $legacy.Name -ne 'LocalDev-TSVoxelGIprototipe' -or ($legacy.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected legacy directory $LegacyDir"
        }
        Remove-Item -LiteralPath $legacy.FullName -Recurse -Force
    }

    $galeRunning = $null -ne (Get-Process -Name 'gale' -ErrorAction SilentlyContinue)
    $argList = @('--game', $GameSlug, '--profile', "`"$ProfileName`"", '--install', "`"$ZipPath`"")
    if (-not $galeRunning) { $argList += '--no-gui' }

    $proc = Start-Process -FilePath $GaleExe -ArgumentList ($argList -join ' ') -PassThru -WindowStyle Hidden
    $InstalledDir = Join-Path $GalePluginsDir $ModName
    $InstalledDll = Join-Path $InstalledDir "$ModName.dll"
    $InstalledManifest = Join-Path $InstalledDir 'manifest.json'
    $ExpectedHash = (Get-FileHash -LiteralPath $BuiltDll -Algorithm SHA256).Hash

    $verified = $false
    try {
        if (-not $galeRunning) {
            if (-not $proc.WaitForExit(20000)) { throw 'Gale CLI timed out.' }
            if ($proc.ExitCode -ne 0) { throw "Gale CLI exited with code $($proc.ExitCode)." }
        }
        for ($i = 0; $i -lt 60; $i++) {
            if ((Test-Path -LiteralPath $InstalledDll) -and (Test-Path -LiteralPath $InstalledManifest)) {
                $m = Get-Content -LiteralPath $InstalledManifest -Raw -Encoding UTF8 | ConvertFrom-Json
                $h = (Get-FileHash -LiteralPath $InstalledDll -Algorithm SHA256 -ErrorAction SilentlyContinue).Hash
                if ($m.version_number -eq $Version -and $h -eq $ExpectedHash) {
                    $verified = $true
                    break
                }
            }
            Start-Sleep -Milliseconds 250
        }
    }
    finally {
        if ($galeRunning -and -not $proc.HasExited) {
            Start-Sleep -Milliseconds 400
            try { $proc.Kill() } catch { }
        }
    }
    if (-not $verified) {
        throw "Gale profile '$ProfileName' did not update '$InstalledDll' to v$Version ($ExpectedHash)."
    }
    Write-Host "Installed and verified in Gale profile '$ProfileName' (SHA-256: $ExpectedHash)." -ForegroundColor Green
}
