[CmdletBinding()]
param(
    [string] $StableClosure,
    [string] $SourceArchive,
    [string] $PolySharpGenerator
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$artifacts = Join-Path $repository 'artifacts/vt7'
if (-not $StableClosure) { $StableClosure = Join-Path $artifacts 'sshnet-stable/bin/Release' }
if (-not $SourceArchive) { $SourceArchive = Join-Path $artifacts 'deps/sshnet-2026.0.1-source.zip' }
if (-not $PolySharpGenerator) {
    $PolySharpGenerator = Join-Path $env:USERPROFILE '.nuget/packages/polysharp/1.16.0/analyzers/dotnet/cs/PolySharp.SourceGenerators.dll'
}

function Assert-Hash([string] $Path, [string] $Expected) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) {
        throw "Unexpected SHA256 for $Path"
    }
}

$commit = 'eaa52dba9555ca1ce57972557277c46733987dc5'
Assert-Hash $SourceArchive '29E99B3BCAA35D076561A87EC7B0436D6DC0A35486C5D09C578E4EC813F129BE'
Assert-Hash $PolySharpGenerator '1B1FAA7D7F8EFD1655264D23642192DA9590ED57F4091DF19B0129F68F07703A'
Assert-Hash (Join-Path $StableClosure 'Renci.SshNet.dll') '13D4D463F37E2976C932A2C83E8D6A473E21EC6CFC6DA07FDD3D088E8D8CC5AC'
$dotnet = (Get-Command dotnet.exe).Source
$compiler = Join-Path (Split-Path $dotnet) 'sdk/11.0.100/Roslyn/bincore/csc.dll'
Assert-Hash $compiler 'F468D8DC285BCCF5EA3B7FBB415AA6D8B42A6BF80BE9A91D5E91530A40F274EB'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.6.2'
$prototype = Join-Path $artifacts 'sl014-upstream-prototype'
$work = Join-Path $prototype ('build-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
[IO.Directory]::CreateDirectory($work) | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $SourceArchive).Path)
try {
    $prefix = "SSH.NET-$commit/"
    foreach ($entry in $zip.Entries) {
        if ($entry.FullName -like ($prefix + 'src/Renci.SshNet/*.cs')) {
            $path = Join-Path $work $entry.FullName.Substring($prefix.Length)
            [IO.Directory]::CreateDirectory((Split-Path $path)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $path)
        }
    }
    foreach ($notice in 'LICENSE', 'THIRD-PARTY-NOTICES.TXT') {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($prefix + $notice), (Join-Path $work $notice))
    }
} finally {
    $zip.Dispose()
}

$oldCeiling = $env:GIT_CEILING_DIRECTORIES
try {
    $env:GIT_CEILING_DIRECTORIES = $prototype
    & git -C $work apply --whitespace=error (Join-Path $PSScriptRoot 'sshnet-2026.0.1-ordered-endpoints.patch')
    if ($LASTEXITCODE -ne 0) { throw 'Endpoint patch failed to apply to the pinned source.' }
} finally {
    $env:GIT_CEILING_DIRECTORIES = $oldCeiling
}

# This diagnostic deliberately has its own unsigned identity and client version banner.
$identity = Join-Path $work 'PrototypeIdentity.cs'
$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText($identity, @'
using System.Reflection;
[assembly: AssemblyVersion("2026.0.1.4")]
[assembly: AssemblyFileVersion("2026.0.1.4")]
[assembly: AssemblyInformationalVersion("2026.0.1-vt7-sl014-local")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.6.2")]
internal static class ThisAssembly { internal const string NuGetPackageVersion = "2026.0.1-vt7-sl014-local"; }
'@, $utf8)

$built = Join-Path $work 'Renci.SshNet.dll'
$options = New-Object 'System.Collections.Generic.List[string]'
$options.AddRange([string[]]@('/nostdlib+', '/target:library', '/optimize+', '/deterministic+',
    '/langversion:14', '/define:NETFRAMEWORK;NET462;NET462_OR_GREATER',
    '/nowarn:8602,8604,8777', '/warnaserror+', '/out:Renci.SshNet.dll', "/pathmap:`"$work=/_/sshnet`""))
foreach ($ref in @('mscorlib', 'System', 'System.Core', 'System.Xml', 'System.Xml.Linq',
                    'System.Numerics', 'System.Data', 'System.Runtime.Serialization')) {
    $path = Join-Path $framework "$ref.dll"
    $options.Add("/reference:`"$path`"")
}
foreach ($file in Get-ChildItem (Join-Path $framework 'Facades') -Filter '*.dll' | Sort-Object Name) {
    $options.Add("/reference:`"$($file.FullName)`"")
}
$dependencies = @(
    'BouncyCastle.Cryptography', 'Microsoft.Bcl.AsyncInterfaces', 'Microsoft.Bcl.Cryptography',
    'Microsoft.Extensions.DependencyInjection.Abstractions', 'Microsoft.Extensions.Logging.Abstractions',
    'System.Buffers', 'System.Formats.Asn1', 'System.Memory', 'System.Numerics.Vectors',
    'System.Runtime.CompilerServices.Unsafe', 'System.Threading.Tasks.Extensions'
)
foreach ($dependency in $dependencies) {
    $path = (Resolve-Path (Join-Path $StableClosure "$dependency.dll")).Path
    $options.Add("/reference:`"$path`"")
}
$tuple = (Resolve-Path (Join-Path $artifacts 'sshnet-stable/nuget/system.valuetuple/4.6.2/lib/net462/System.ValueTuple.dll')).Path
Assert-Hash $tuple '400E432AF60A6A2B3EEDEC5908BE7E7AE0D063ECF0052595F7CD6CFFB7E4E98E'
$options.Add("/reference:`"$tuple`"")
function Add-SourceFiles([string] $Folder) {
    $sources = [IO.Directory]::GetFiles($Folder, '*.cs', [IO.SearchOption]::AllDirectories)
    [Array]::Sort($sources, [StringComparer]::Ordinal)
    foreach ($path in $sources) {
        $relative = $path.Substring($work.Length + 1)
        $options.Add("`"$relative`"")
    }
}
$options.Add('PrototypeIdentity.cs')
Add-SourceFiles (Join-Path $work 'src')
$response = Join-Path $work 'compiler.rsp'
$generated = [IO.Directory]::CreateDirectory((Join-Path $work 'generated')).FullName
Push-Location $work
try {
    # PolySharp emits types in an unstable order. Materialize its source, then
    # compile the same sources in ordinal path order to get reproducible IL.
    [IO.File]::WriteAllLines($response, $options.ToArray(), $utf8)
    & $dotnet $compiler /noconfig /nologo "@$response" "/analyzer:$PolySharpGenerator" "/generatedfilesout:$generated"
    if ($LASTEXITCODE -ne 0) { throw 'PolySharp source generation failed.' }
    Add-SourceFiles $generated
    [IO.File]::WriteAllLines($response, $options.ToArray(), $utf8)
    & $dotnet $compiler /noconfig /nologo "@$response"
    if ($LASTEXITCODE -ne 0) { throw 'Prototype compilation failed.' }
} finally {
    Pop-Location
}

$output = Join-Path (Join-Path $prototype 'bin') ((Get-FileHash -LiteralPath $built).Hash)
[IO.Directory]::CreateDirectory($output) | Out-Null
foreach ($dependency in $dependencies) {
    Copy-Item -LiteralPath (Join-Path $StableClosure "$dependency.dll") -Destination $output -Force
}
Copy-Item -LiteralPath $built -Destination $output -Force
$licenses = [IO.Directory]::CreateDirectory((Join-Path $output 'licenses')).FullName
Copy-Item -LiteralPath (Join-Path $work 'LICENSE') -Destination (Join-Path $licenses 'SSH.NET-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $work 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $licenses 'SSH.NET-THIRD-PARTY-NOTICES.txt') -Force
$lock = Get-Content -Raw (Join-Path $PSScriptRoot '../SshNetStable/packages.lock.json') | ConvertFrom-Json
foreach ($package in $lock.dependencies.'.NETFramework,Version=v4.8'.PSObject.Properties) {
    $id = $package.Name.ToLowerInvariant()
    $version = $package.Value.resolved
    $packageDir = Join-Path $artifacts "sshnet-stable/nuget/$id/$version"
    $dest = [IO.Directory]::CreateDirectory((Join-Path $licenses "$id-$version")).FullName
    Get-ChildItem -LiteralPath $packageDir -File | Where-Object {
        $_.Extension -eq '.nuspec' -or $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES|README\.md$|PACKAGE\.md$)'
    } | Copy-Item -Destination $dest -Force
}
Get-FileHash -LiteralPath (Join-Path $output 'Renci.SshNet.dll') -Algorithm SHA256
