param([string]$DalamudPath = "$env:APPDATA\XIVLauncher\addon\Hooks\dev", [string]$RuntimePath = '', [switch]$UseSdk)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Path $dist -Force | Out-Null
if (!(Test-Path (Join-Path $DalamudPath 'Dalamud.dll'))) { throw "Invalid DalamudPath: $DalamudPath" }
if ($UseSdk) {
    dotnet build (Join-Path $root 'InventoryTidy.csproj') -c Release -o $dist "-p:DalamudLibPath=$DalamudPath"
    if ($LASTEXITCODE) { throw 'SDK build failed.' }
} else {
    # Offline Windows build using the Roslyn compiler bundled in PowerShell 7.
    # Compile against the installed FFXIV launcher .NET 10 and Dalamud assemblies.
    if (!$RuntimePath) {
        $RuntimePath = (Get-ChildItem "$env:APPDATA\XIVLauncher\runtime\shared\Microsoft.NETCore.App" -Directory | Where-Object Name -Like '10.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).FullName
    }
    if (!(Test-Path (Join-Path $RuntimePath 'System.Runtime.dll'))) { throw "Missing .NET 10 runtime: $RuntimePath" }
    Add-Type -Path (Join-Path $PSHOME 'Microsoft.CodeAnalysis.dll')
    Add-Type -Path (Join-Path $PSHOME 'Microsoft.CodeAnalysis.CSharp.dll')
    $references = [System.Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
    foreach ($file in Get-ChildItem $RuntimePath -Filter '*.dll') {
        try { [void][System.Reflection.AssemblyName]::GetAssemblyName($file.FullName) } catch { continue }
        $references.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($file.FullName))
    }
    $frameworkRefs = 'Dalamud','Dalamud.Common','Dalamud.Bindings.ImGui','FFXIVClientStructs','InteropGenerator.Runtime','Lumina','Lumina.Excel','Serilog','Newtonsoft.Json','TerraFX.Interop.Windows'
    $pluginRefs = [System.Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new($references)
    foreach ($name in $frameworkRefs) { $pluginRefs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile((Join-Path $DalamudPath "$name.dll"))) }
    function Compile($sources, $refs, $out, $kind) {
        $parse = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithLanguageVersion([Microsoft.CodeAnalysis.CSharp.LanguageVersion]::Latest)
        $trees = [System.Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
        foreach ($src in $sources) { $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($src), $parse, $src)) }
        $opts = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new($kind).WithAllowUnsafe($true).WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithPlatform([Microsoft.CodeAnalysis.Platform]::X64).WithNullableContextOptions([Microsoft.CodeAnalysis.NullableContextOptions]::Enable).WithDeterministic($true)
        $comp = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create([IO.Path]::GetFileNameWithoutExtension($out), $trees, $refs, $opts)
        $stream = [IO.File]::Create($out)
        try { $result = $comp.Emit($stream) } finally { $stream.Dispose() }
        $result.Diagnostics | Where-Object Severity -ge ([Microsoft.CodeAnalysis.DiagnosticSeverity]::Warning) | ForEach-Object { Write-Host $_.ToString() }
        if (!$result.Success) { throw "Compilation failed: $out" }
        Write-Host "Compiled $out"
    }
    Compile (Get-ChildItem (Join-Path $root 'src') -Filter '*.cs' | ForEach-Object FullName) $pluginRefs (Join-Path $dist 'InventoryTidy.dll') ([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
    Compile @((Join-Path $root 'src\SortPlan.cs'),(Join-Path $root 'tests\SortPlanTests.cs')) $references (Join-Path $dist 'SortPlanTests.dll') ([Microsoft.CodeAnalysis.OutputKind]::ConsoleApplication)
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"},"rollForward":"LatestMinor"}}' | Set-Content -Encoding utf8 (Join-Path $dist 'SortPlanTests.runtimeconfig.json')
    $dotnet = Join-Path (Split-Path (Split-Path (Split-Path $RuntimePath -Parent) -Parent) -Parent) 'dotnet.exe'
    & $dotnet (Join-Path $dist 'SortPlanTests.dll')
    if ($LASTEXITCODE) { throw 'Sorting tests failed.' }
}
Copy-Item (Join-Path $root 'InventoryTidy.json') (Join-Path $dist 'InventoryTidy.json') -Force
if (!$UseSdk) {
    '{"runtimeTarget":{"name":".NETCoreApp,Version=v10.0","signature":""},"compilationOptions":{},"targets":{".NETCoreApp,Version=v10.0":{"InventoryTidy/1.2.0.0":{"runtime":{"InventoryTidy.dll":{}}}}},"libraries":{"InventoryTidy/1.2.0.0":{"type":"project","serviceable":false,"sha512":""}}}' | Set-Content -Encoding utf8 (Join-Path $dist 'InventoryTidy.deps.json')
}
$manifest = Get-Content (Join-Path $root 'InventoryTidy.json') -Raw | ConvertFrom-Json -AsHashtable
$raw = 'https://raw.githubusercontent.com/mjtaylor31666/InventoryTidy/main/latest.zip'
$manifest.DownloadLinkInstall = $raw
$manifest.DownloadLinkUpdate = $raw
$manifest.DownloadLinkTesting = $raw
$manifest.DownloadCount = 0
$manifest.LastUpdate = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
ConvertTo-Json -InputObject @($manifest) -Depth 6 | Set-Content -Encoding utf8 (Join-Path $root 'pluginmaster.json')
Compress-Archive -LiteralPath (Join-Path $dist 'InventoryTidy.dll'),(Join-Path $dist 'InventoryTidy.json'),(Join-Path $dist 'InventoryTidy.deps.json') -DestinationPath (Join-Path $root 'latest.zip') -Force
Write-Host 'Created latest.zip and pluginmaster.json.'


