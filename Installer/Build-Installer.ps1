<#
.SYNOPSIS
Builds the installer of Smart Quiet Cinema with one command.

.DESCRIPTION
Publishes the application and its helper as a self-contained Release build for x64, combines and examines the files, compiles the installer and prints its path and SHA-256.
It installs and starts nothing except the helper with two tasks that only read. The installer is not signed. Needs the .NET SDK with the MAUI workload for Windows.

The compiler of Inno Setup comes from the NuGet package Tools.InnoSetup. The script downloads it once, and accepts only the known SHA-256 and a valid signature.

.PARAMETER Version
Replaces the version of Directory.Build.props, only for a test of an upgrade or a downgrade.

.PARAMETER OutputFolder
Where the installer is written, by default Installer\out. An existing installer with the same name is replaced.

.EXAMPLE
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Installer\Build-Installer.ps1
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$OutputFolder
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # The progress display makes a download in Windows PowerShell 5.1 many times slower.

if (-not $OutputFolder) { $OutputFolder = Join-Path $PSScriptRoot 'out' } # Windows PowerShell 5.1 does not know the folder in a default value.
$repository = Split-Path -Parent $PSScriptRoot
$work = Join-Path $PSScriptRoot 'obj'
$payload = Join-Path $work 'payload'
$manifestName = 'SmartQuietCinema.files.txt'
$noticesName = 'ThirdPartyNotices.txt'
$framework = 'net10.0-windows10.0.19041.0'
$languages = 'be', 'be-Latn', 'de', 'es', 'ru', 'uk'

$mitLicense = @'
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without
restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom
the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE
AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,
ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
'@

$innoVersion = '7.1.1'
$innoSource = "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$innoVersion/tools.innosetup.$innoVersion.nupkg"
$innoSha256 = '116cc1548c861f2f9bb9aef9b3017ed834e49804b6435853a8b6ba2e8f76ba67'
$innoSigner = 'CN=Pyrsys B.V.,*'

function Write-Step([string]$Text) { Write-Host "== $Text" -ForegroundColor Cyan }

# Runs a program and stops with a clear message when it fails.
function Invoke-Program([string]$Name, [string]$Path, [string[]]$Arguments) {
    & $Path @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE. See the messages above." }
}

# Deletes and creates a folder of this script.
function Reset-Folder([string]$Path) {
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force }
    New-Item -ItemType Directory -Path $Path | Out-Null
}

# Returns the verified compiler. The package is checked on every build, not only after the download.
function Get-Compiler {
    $package = Join-Path $work "tools.innosetup.$innoVersion.nupkg"
    if (-not (Test-Path -LiteralPath $package)) {
        Write-Step "Download Inno Setup $innoVersion"
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        try { Invoke-WebRequest -Uri $innoSource -OutFile "$package.part" -UseBasicParsing }
        catch { throw "Inno Setup could not be downloaded from $innoSource. Store the file as $package to build without a connection. $($_.Exception.Message)" }
        Move-Item -LiteralPath "$package.part" -Destination $package
    }
    $hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
    if ($hash -ne $innoSha256) { throw "The Inno Setup package is not the expected one. SHA-256: $hash. Delete $package and try again." }
    $folder = Join-Path $work "InnoSetup-$innoVersion"
    Reset-Folder $folder
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($package, $folder)
    $compiler = Join-Path $folder 'tools\ISCC.exe'
    $signature = Get-AuthenticodeSignature -LiteralPath $compiler
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike $innoSigner) { throw "The signature of $compiler is not valid: $($signature.Status)." }
    return $compiler
}

# Adds the files of the helper. Both programs share the runtime, so a file with the same name must be the same file, or the same version of the same assembly: the publication of
# the application compiles assemblies in advance, which changes their content but not their identity.
function Add-Helper([string]$Source) {
    foreach ($file in Get-ChildItem -LiteralPath $Source -File -Recurse) {
        $relative = $file.FullName.Substring($Source.Length + 1)
        $target = Join-Path $payload $relative
        if (-not (Test-Path -LiteralPath $target)) {
            if ($relative -notlike 'SmartQuietCinema.Helper.*') { throw "The helper needs $relative, which the application does not have. Check whether both use the same packages." }
            Copy-Item -LiteralPath $file.FullName -Destination $target
        } elseif ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
            $ofApplication = [Reflection.AssemblyName]::GetAssemblyName($target).FullName
            $ofHelper = [Reflection.AssemblyName]::GetAssemblyName($file.FullName).FullName
            if ($ofApplication -ne $ofHelper) { throw "$relative differs: $ofApplication and $ofHelper." }
        }
    }
}

# Collects the license texts of all packages in the payload, because most of them require it.
function Write-Notices {
    $cache = ((& dotnet nuget locals global-packages --list) -join '') -replace '^.*?global-packages:\s*', ''
    $names = @{}
    foreach ($name in 'SmartQuietCinema.Maui', 'SmartQuietCinema.Helper') {
        $dependencies = Get-Content -LiteralPath (Join-Path $payload "$name.deps.json") -Raw | ConvertFrom-Json
        foreach ($library in $dependencies.libraries.PSObject.Properties) { if ($library.Value.type -in 'package', 'runtimepack') { $names[$library.Name -replace '^runtimepack\.', ''] = $true } }
    }
    $texts = @{}
    $builder = New-Object Text.StringBuilder
    [void]$builder.AppendLine('Smart Quiet Cinema contains the following components of other authors. VB-CABLE is not one of them.')
    foreach ($name in $names.Keys | Sort-Object) {
        $folder = Join-Path $cache $name.ToLowerInvariant().Replace('/', '\')
        if (-not (Test-Path -LiteralPath $folder)) { throw "The package $name was not found in $cache, so its license is unknown." }
        [xml]$description = Get-Content -LiteralPath (Get-ChildItem -LiteralPath $folder -Filter *.nuspec | Select-Object -First 1).FullName -Raw -Encoding UTF8
        $metadata = $description.package.metadata
        [void]$builder.AppendLine().AppendLine(('=' * 100)).AppendLine("$name, $($metadata.authors)")
        foreach ($field in 'copyright', 'license', 'licenseUrl', 'projectUrl') {
            $node = $metadata.SelectSingleNode("*[local-name()='$field']")
            if ($null -ne $node -and $node.InnerText -and $node.InnerText -notlike '*deprecateLicenseUrl*') { [void]$builder.AppendLine("${field}: $($node.InnerText)") }
        }
        foreach ($text in Get-ChildItem -LiteralPath $folder -File -Recurse | Where-Object { $_.Name -match '^(license|third-?party-?notices|notice)(\.txt|\.md)?$' }) {
            $content = [IO.File]::ReadAllText($text.FullName)
            if ($texts.ContainsKey($content)) { [void]$builder.AppendLine("$($text.Name): the same text as for $($texts[$content])") }
            else {
                $texts[$content] = $name
                [void]$builder.AppendLine().AppendLine($content)
            }
        }
    }
    [void]$builder.AppendLine().AppendLine(('=' * 100)).AppendLine('The license of every component above with "license: MIT" and its copyright line:').AppendLine().AppendLine($mitLicense)
    [IO.File]::WriteAllText((Join-Path $payload $noticesName), $builder.ToString(), (New-Object Text.UTF8Encoding($true)))
}

# Examines what will be installed, and writes the list that the installer uses for its own check.
function Test-Payload {
    foreach ($name in 'SmartQuietCinema.Maui.exe', 'SmartQuietCinema.Maui.dll', 'SmartQuietCinema.Maui.pri', 'SmartQuietCinema.Helper.exe', 'SmartQuietCinema.Helper.dll', 'coreclr.dll', 'hostfxr.dll', 'Microsoft.ui.xaml.dll', 'NAudio.Wasapi.dll', 'appicon.ico', $noticesName) {
        if (-not (Test-Path -LiteralPath (Join-Path $payload $name))) { throw "$name is missing in the payload." }
    }
    foreach ($language in $languages) { if (-not (Test-Path -LiteralPath (Join-Path $payload "$language\SmartQuietCinema.Maui.resources.dll"))) { throw "The language $language is missing in the payload." } }
    $files = @(Get-ChildItem -LiteralPath $payload -File -Recurse)
    # No files of VB-Audio, no drivers, no packages and nothing of a development computer.
    $forbidden = @($files | Where-Object { $_.Name -match '(?i)^vb(audio|cable|-)|\.(sys|inf|cat|zip|pdb|pfx|snk|user)$' -or $_.VersionInfo.CompanyName -match '(?i)vb-?audio|burel' })
    if ($forbidden.Count -gt 0) { throw "These files must not be installed: $(($forbidden | ForEach-Object Name) -join ', ')." }
    foreach ($name in 'SmartQuietCinema.Maui.exe', 'SmartQuietCinema.Helper.exe') {
        $found = (Get-Item -LiteralPath (Join-Path $payload $name)).VersionInfo.FileVersion
        if ($found -ne "$Version.0") { throw "$name has the version $found instead of $Version." }
    }

    # Two tasks that only read, or do nothing. They show that the helper finds its runtime in the combined folder. The values are in Program.cs of the helper.
    $helper = Join-Path $payload 'SmartQuietCinema.Helper.exe'
    $unknown = (Start-Process -FilePath $helper -ArgumentList 'unknown' -Wait -PassThru).ExitCode
    $status = (Start-Process -FilePath $helper -ArgumentList 'data-status', $recoveryFormat -Wait -PassThru).ExitCode
    if ($unknown -ne 2 -or ($status -band 0x7FFE0000) -ne 0x60000000) { throw ('The helper does not work in the payload: {0}, 0x{1:X8}.' -f $unknown, $status) }

    $lines = foreach ($file in $files | Sort-Object FullName) {
        $relative = $file.FullName.Substring($payload.Length + 1)
        if ($relative -match '[^\x20-\x7E]|\|') { throw "The installer cannot check the file name $relative." }
        "$relative|$($file.Length)"
    }
    [IO.File]::WriteAllLines((Join-Path $payload $manifestName), [string[]]$lines, [Text.Encoding]::ASCII)
    Write-Host ("{0} files, {1:N1} MB" -f $files.Count, (($files | Measure-Object Length -Sum).Sum / 1MB))
}

Write-Step 'Check the prerequisites'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'The .NET SDK was not found. Install it together with the MAUI workload for Windows.' }
New-Item -ItemType Directory -Path $work, $OutputFolder -Force | Out-Null
$OutputFolder = (Resolve-Path -LiteralPath $OutputFolder).ProviderPath
$application = Join-Path $repository 'SmartQuietCinema.Maui\SmartQuietCinema.Maui.csproj'
$helperProject = Join-Path $repository 'SmartQuietCinema.Helper\SmartQuietCinema.Helper.csproj'
if (-not $Version) { $Version = ("" + (& dotnet msbuild $helperProject -getProperty:Version)).Trim() }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "The version '$Version' has not the form Major.Minor.Patch. See Directory.Build.props." }
# The format of the recovery records that this version can read. Both records have the same format today; the installer needs a change when this is different.
$formats = @('RoutingRecoveryState.cs', 'ApplicationRoutingState.cs' | ForEach-Object { [regex]::Match([IO.File]::ReadAllText((Join-Path $repository "SmartQuietCinema.Core\Routing\$_")), 'const int CurrentVersion = (\d+);').Groups[1].Value } | Select-Object -Unique)
if ($formats.Count -ne 1 -or -not $formats[0]) { throw 'The format of the recovery records was not found, or the two formats are different.' }
$recoveryFormat = $formats[0]
$compiler = Get-Compiler

Write-Step "Publish version $Version"
$publications = @{ app = $application; helper = $helperProject }
# Without the earlier results, because the manifest of MAUI keeps the version of the build before.
foreach ($name in 'SmartQuietCinema.Maui', 'SmartQuietCinema.Helper', 'SmartQuietCinema.Core', 'SmartQuietCinema.Platform.Windows') {
    $earlier = Join-Path $repository "$name\obj\Release"
    if (Test-Path -LiteralPath $earlier) { Remove-Item -LiteralPath $earlier -Recurse -Force }
}
foreach ($name in 'app', 'helper') {
    $folder = Join-Path $work $name
    Reset-Folder $folder
    $options = if ($name -eq 'app') { '-f', $framework, '-p:RuntimeIdentifierOverride=win-x64', '-p:WindowsPackageType=None', '-p:WindowsAppSDKSelfContained=true', '-p:SelfContained=true' } else { '-r', 'win-x64', '--self-contained' }
    Invoke-Program "The publication of $name" 'dotnet' (@('publish', $publications[$name], '-c', 'Release', "-p:SmartQuietCinemaVersion=$Version", '-p:DebugType=none', '-o', $folder, '--nologo', '-v', 'q') + $options)
}

Write-Step 'Combine and examine the files'
Reset-Folder $payload
Copy-Item -Path (Join-Path $work 'app\*') -Destination $payload -Recurse
Get-ChildItem -LiteralPath $payload -Filter *.pdb -Recurse | Remove-Item # Of packages. They are of no use for the user.
Get-ChildItem -LiteralPath (Join-Path $work 'helper') -Filter *.pdb -Recurse | Remove-Item
Add-Helper (Join-Path $work 'helper')
Write-Notices
Test-Payload

Write-Step 'Compile the installer'
$installer = Join-Path $OutputFolder "SmartQuietCinema-Setup-$Version-x64.exe"
if (Test-Path -LiteralPath $installer) { Remove-Item -LiteralPath $installer }
Invoke-Program 'Inno Setup' $compiler @('--quiet-progress', '--no-signing', "--output-dir=$OutputFolder", "/DAppVersion=$Version", "/DPayloadFolder=$payload", "/DRecoveryFormat=$recoveryFormat", (Join-Path $PSScriptRoot 'SmartQuietCinema.iss'))
if (-not (Test-Path -LiteralPath $installer)) { throw "Inno Setup reported no error, but $installer does not exist." }
$information = (Get-Item -LiteralPath $installer).VersionInfo
if ($information.FileVersion.Trim() -notlike "$Version*") { throw "The installer has the version $($information.FileVersion) instead of $Version." }
$sha256 = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
[IO.File]::WriteAllText("$installer.sha256", "$sha256 *$(Split-Path -Leaf $installer)`r`n", [Text.Encoding]::ASCII)

Write-Step 'Finished. The installer is not signed, so Windows shows an unknown publisher'
[pscustomobject]@{ Installer = $installer; Version = $Version; Bytes = (Get-Item -LiteralPath $installer).Length; Sha256 = $sha256 } | Format-List | Out-Host
