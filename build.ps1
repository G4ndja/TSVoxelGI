param(
    [switch]$RebuildShader,
    [switch]$SkipTests,     # only skips the GPU tests; a changed shader is always tested
    [switch]$SkipGale,
    [string]$ProfileName = 'ModDevMain',
    [string]$GaleExe = 'C:\Program Files\Gale\gale.exe'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$Root = $PSScriptRoot
$ModName = 'TSVoxelGI'
$Csproj = Join-Path $Root "$ModName.csproj"
$ManifestPath = Join-Path $Root 'package\manifest.json'
$Bundle = Join-Path $Root 'shader\tsvoxelgi.bundle'
$Stamp = "$Bundle.sha256"
$Shaders = 'TSVoxelGICommon.hlsl', 'TSVoxelGIScreen.hlsl', 'TSVoxelGIRaster.hlsl', 'TSVoxelGI.shader',
    'TSVoxelGIVoxel.compute', 'TSVoxelGIDDGI.compute'
# The renderer without the parts that need the game. Tests run exactly this code.
$Core = 'GiMath.cs', 'GiUtil.cs', 'GiState.cs', 'ProbeScheduler.cs', 'LightScene.cs', 'VoxelVolume.cs', 'GiRenderer.cs',
    'TsUi.cs', 'GiWindow.cs'

# 1. One version everywhere
$Manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$Version = $Manifest.version_number
[xml]$Project = Get-Content -LiteralPath $Csproj -Raw
$ProjectVersion = $Project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$Plugin = Get-Content -LiteralPath (Join-Path $Root 'src\GiPlugin.cs') -Raw -Encoding UTF8
if ($Version -ne $ProjectVersion -or $Plugin -notmatch ('PluginVersion = "' + [regex]::Escape($Version) + '"')) {
    throw "Version mismatch: manifest $Version, csproj $ProjectVersion, or PluginVersion in GiPlugin.cs."
}
if ($Manifest.name -cne $ModName -or $Manifest.description.Length -gt 250) { throw 'Check the name and description in manifest.json.' }
if (!(Select-String -LiteralPath (Join-Path $Root 'CHANGELOG.md') -Pattern "^## v$([regex]::Escape($Version))$" -Quiet)) {
    throw "CHANGELOG.md has no entry for v$Version."
}
Write-Host "Building $ModName v$Version" -ForegroundColor Cyan

# 2. Shader bundle and GPU tests. File times change on checkout, so compare contents.
function Get-Stamp {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $lines = foreach ($name in $Shaders) {
            $text = [IO.File]::ReadAllText((Join-Path $Root "shader\$name")).Replace("`r`n", "`n")
            [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-', '') + "  $name"
        }
    }
    finally { $sha.Dispose() }
    ($lines + ((Get-FileHash -LiteralPath $Bundle -Algorithm SHA256).Hash + '  tsvoxelgi.bundle')) -join "`n"
}
$Stale = $RebuildShader -or !(Test-Path -LiteralPath $Bundle) -or !(Test-Path -LiteralPath $Stamp) -or
    [IO.File]::ReadAllText($Stamp).Replace("`r`n", "`n").Trim() -cne (Get-Stamp)

if ($Stale -or !$SkipTests) {
    $Unity = Get-ChildItem 'C:\Program Files\Unity\Hub\Editor' -Directory -ErrorAction SilentlyContinue |
        Where-Object Name -like '2021.3.*' | Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName 'Editor\Unity.exe' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$Unity) { throw 'A Unity 2021.3 editor is needed for shaders and tests.' }
    # The project stays in obj, so the next run skips the import.
    $Lab = Join-Path $Root 'obj\UnityTests'
    New-Item -ItemType Directory -Force -Path "$Lab\Assets\Editor", "$Lab\Packages", "$Lab\ProjectSettings" | Out-Null
    [IO.File]::WriteAllText("$Lab\Packages\manifest.json", '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0","com.unity.modules.physics":"1.0.0","com.unity.modules.imgui":"1.0.0","com.unity.postprocessing":"3.2.2"}}')
    [IO.File]::WriteAllText("$Lab\ProjectSettings\ProjectVersion.txt", "m_EditorVersion: $(Split-Path (Split-Path (Split-Path $Unity)) -Leaf)")
    foreach ($name in $Shaders) { Copy-Item -LiteralPath (Join-Path $Root "shader\$name") -Destination "$Lab\Assets" -Force }
    foreach ($name in $Core) { Copy-Item -LiteralPath (Join-Path $Root "src\$name") -Destination "$Lab\Assets\Editor" -Force }
    Copy-Item -LiteralPath (Join-Path $Root 'shader\BuildVoxelGiShader.cs'), (Join-Path $Root 'tests\GiTests.cs'), (Join-Path $Root 'tests\UiTests.cs') -Destination "$Lab\Assets\Editor" -Force

    $Log = Join-Path $Lab 'tests.log'
    Write-Host 'Building shaders and running GPU tests (about a minute)...' -ForegroundColor Yellow
    $Process = Start-Process -FilePath $Unity -WindowStyle Hidden -PassThru -ArgumentList (
        '-batchmode -force-d3d11 -quit -projectPath "{0}" -executeMethod GiTests.All -logFile "{1}"' -f $Lab, $Log)
    $null = $Process.Handle
    if (!$Process.WaitForExit(420000)) { $Process.Kill(); throw "Unity did not finish in 7 minutes. See $Log" }
    Select-String -LiteralPath $Log -Pattern '^GITEST ' -Encoding UTF8 | ForEach-Object { Write-Host "  $($_.Line.Substring(7))" }
    $Problems = Select-String -LiteralPath $Log -Pattern 'Shader error|error CS|is not set|Kernel at index .* is invalid|temporary render texture .* not found'
    if ($Process.ExitCode -ne 0 -or $Problems -or !(Select-String -LiteralPath $Log -Pattern '^GITEST PASSED' -Quiet)) {
        $Problems | Select-Object -First 10 | ForEach-Object { Write-Host $_.Line -ForegroundColor Red }
        throw "Shaders or tests failed. See $Log"
    }
    if ($Stale) {
        Copy-Item -LiteralPath "$Lab\Build\tsvoxelgi.bundle" -Destination $Bundle -Force
        [IO.File]::WriteAllText($Stamp, (Get-Stamp) + "`n")
    }
}

# 3. DLL with the bundle from disk inside
dotnet build $Csproj -c Release --nologo | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed.' }
$Dll = Join-Path $Root "bin\Release\netstandard2.1\$ModName.dll"
$Stream = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Dll)).GetManifestResourceStream("$ModName.Shader")
try {
    if (!$Stream -or (Get-FileHash -InputStream $Stream).Hash -ne (Get-FileHash -LiteralPath $Bundle).Hash) { throw 'The DLL holds an old shader bundle.' }
}
finally { if ($Stream) { $Stream.Dispose() } }

# 4. ZIP
$Dist = Join-Path $Root 'dist'
New-Item -ItemType Directory -Path $Dist -Force | Out-Null
$ZipPath = Join-Path $Dist "$ModName-$Version.zip"
$Part = "$ZipPath.tmp"
if (Test-Path -LiteralPath $Part) { Remove-Item -LiteralPath $Part }
$Zip = [IO.Compression.ZipFile]::Open($Part, [IO.Compression.ZipArchiveMode]::Create)
try {
    $Files = [ordered]@{
        'manifest.json' = $ManifestPath
        'README.md' = Join-Path $Root 'README.md'
        'CHANGELOG.md' = Join-Path $Root 'CHANGELOG.md'
        'LICENSE' = Join-Path $Root 'LICENSE'
        'THIRD-PARTY-NOTICES.md' = Join-Path $Root 'THIRD-PARTY-NOTICES.md'
        'icon.png' = Join-Path $Root 'package\icon.png'
        "plugins/$ModName.dll" = $Dll
    }
    foreach ($File in $Files.GetEnumerator()) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($Zip, $File.Value, $File.Key)
    }
}
finally { $Zip.Dispose() }
Move-Item -LiteralPath $Part -Destination $ZipPath -Force
Write-Host "Packaged $ZipPath" -ForegroundColor Green
if ($SkipGale) { return }

# 5. Gale
if (Get-Process -Name TaleSpire -ErrorAction SilentlyContinue) { throw 'Close TaleSpire before installing.' }
$Plugins = Join-Path $env:APPDATA "com.kesomannen.gale\talespire\profiles\$ProfileName\BepInEx\plugins"
$Target = Join-Path $Plugins $ModName
# Up to 0.5.1 the mod was called TSVoxelGIprototipe. Two copies would light the board twice.
Get-ChildItem -LiteralPath $Plugins -Recurse -File -Filter "$ModName*.dll" | Where-Object DirectoryName -ne $Target | ForEach-Object {
    Rename-Item -LiteralPath $_.FullName -NewName "$($_.Name).disabled"
    Write-Host "Disabled the old copy $($_.FullName)" -ForegroundColor Yellow
}
$GaleOpen = $null -ne (Get-Process -Name gale -ErrorAction SilentlyContinue)
$Arguments = "--game talespire --profile `"$ProfileName`" --install `"$ZipPath`""
if (!$GaleOpen) { $Arguments += ' --no-gui' }
$Gale = Start-Process -FilePath $GaleExe -ArgumentList $Arguments -PassThru -WindowStyle Hidden
$null = $Gale.Handle
$Expected = (Get-FileHash -LiteralPath $Dll).Hash
$Installed = $false
for ($i = 0; $i -lt 100 -and !$Installed; $i++) {
    Start-Sleep -Milliseconds 250
    $InstalledDll = Join-Path $Target "$ModName.dll"
    $InstalledManifest = Join-Path $Target 'manifest.json'
    if (!(Test-Path -LiteralPath $InstalledDll) -or !(Test-Path -LiteralPath $InstalledManifest)) { continue }
    try {
        $Installed = (Get-FileHash -LiteralPath $InstalledDll).Hash -eq $Expected -and
            (Get-Content -LiteralPath $InstalledManifest -Raw -Encoding UTF8 | ConvertFrom-Json).version_number -eq $Version
    }
    catch { }   # Gale is still writing
}
if (!$Gale.HasExited -and !$Gale.WaitForExit(3000)) { $Gale.Kill() }    # an open Gale took the job over
if (!$Installed) { throw "Gale did not install v$Version into $Target." }
Write-Host "Installed into Gale profile $ProfileName, SHA-256 $Expected" -ForegroundColor Green
