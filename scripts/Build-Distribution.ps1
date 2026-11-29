#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts'),
    [string]$StagingDirectory = ([System.IO.Path]::GetTempPath()),
    [string]$DotNetPath = 'dotnet',
    [string]$IsccPath,
    [string]$RestoreConfigFile,
    [ValidatePattern('^10\.0\.\d+$')]
    [string]$RuntimeFrameworkVersion,
    [string]$PublishedDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (!$IsWindows) {
    throw 'Kibbo Monitor distributions are built on Windows.'
}

function Resolve-InnoCompiler {
    if ($IsccPath) {
        return (Get-Item -LiteralPath $IsccPath).FullName
    }

    $command = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    foreach ($directory in ${env:ProgramFiles(x86)}, $env:ProgramFiles) {
        if ($directory) {
            $candidate = Join-Path $directory 'Inno Setup 6/ISCC.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                return $candidate
            }
        }
    }

    throw 'Inno Setup 6 compiler not found. Install it or pass -IsccPath.'
}

function Copy-ReleaseNotices {
    param(
        [Parameter(Mandatory)] [string]$Payload,
        [Parameter(Mandatory)] [string]$AssetsFile,
        [Parameter(Mandatory)] [string]$RepoRoot
    )

    $index = Join-Path $Payload 'THIRD-PARTY-NOTICES.txt'
    $licenses = (New-Item -ItemType Directory -Path (Join-Path $Payload 'licenses') -Force).FullName
    Copy-Item -LiteralPath (Join-Path $RepoRoot 'LICENSE') -Destination (Join-Path $Payload 'LICENSE.txt')
    $upstreamLicenses = Import-PowerShellDataFile -LiteralPath (Join-Path $PSScriptRoot 'licenses/Upstream.psd1')
    foreach ($notice in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'licenses') -File) {
        if ($notice.Extension -ne '.psd1') {
            Copy-Item -LiteralPath $notice.FullName -Destination $licenses
        }
    }

    $dependencies = Get-Content -LiteralPath (Join-Path $Payload 'KibboMonitor.App.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    $assets = $null
    $assetFolders = @()
    if (Test-Path -LiteralPath $AssetsFile -PathType Leaf) {
        $assets = Get-Content -LiteralPath $AssetsFile -Raw | ConvertFrom-Json -AsHashtable
        $assetFolders = @($assets.packageFolders.Keys)
    }
    $assetFolders += @($env:NUGET_PACKAGES, (Join-Path $env:USERPROFILE '.nuget/packages')) | Where-Object { $_ }
    $assetFolders = @($assetFolders | Select-Object -Unique)

    $targetName = $dependencies.runtimeTarget.name
    if (!$targetName.EndsWith('/win-x64', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The published dependency manifest does not target win-x64.'
    }
    $target = $dependencies.targets[$targetName]
    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add('Kibbo Monitor third-party notices')
    $lines.Add('')
    $lines.Add('Kibbo Monitor is distributed under the MIT license. See LICENSE.txt.')
    $lines.Add('Third-party components in this win-x64 payload retain their original terms.')
    $lines.Add('Upstream source and original license files are identified below.')
    $lines.Add('Windows .NET runtime licensing guidance')
    $lines.Add('https://github.com/dotnet/core/blob/main/license-information-windows.md')
    $lines.Add('')

    foreach ($entry in $target.GetEnumerator() | Sort-Object Key) {
        $library = $dependencies.libraries[$entry.Key]
        $id, $version = $entry.Key -split '/', 2
        $runtimePack = $id.StartsWith('runtimepack.', [StringComparison]::OrdinalIgnoreCase)
        $managedToolkit = $id -eq 'CommunityToolkit.Mvvm.Reference'
        if ($runtimePack) {
            $id = $id.Substring('runtimepack.'.Length)
            $relative = $id.ToLowerInvariant() + '/' + $version
        }
        elseif ($managedToolkit) {
            $packageKey = if ($assets) {
                $assets.libraries.Keys | Where-Object { $_ -like 'CommunityToolkit.Mvvm/*' } | Select-Object -First 1
            }
            if (!$packageKey) {
                throw 'Restore the app project to resolve the managed MVVM Toolkit package and license.'
            }
            $id, $version = $packageKey -split '/', 2
            $relative = $assets.libraries[$packageKey].path
        }
        elseif ($library.type -eq 'package' -and ($entry.Value['runtime'] -or $entry.Value['native'] -or
            $entry.Value['runtimeTargets'] -or $entry.Value['resources'])) {
            $relative = $library.path
        }
        else {
            continue
        }

        $packagePath = $assetFolders | ForEach-Object { Join-Path $_ $relative } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (!$packagePath) {
            throw "The restored package for $id $version is needed to collect redistribution notices."
        }
        if ($managedToolkit) {
            $sourceAssembly = Join-Path $packagePath 'lib/net8.0/CommunityToolkit.Mvvm.dll'
            $publishedAssembly = Join-Path $Payload 'CommunityToolkit.Mvvm.dll'
            if ((Get-FileHash -LiteralPath $sourceAssembly).Hash -ne (Get-FileHash -LiteralPath $publishedAssembly).Hash) {
                throw "The published MVVM Toolkit assembly does not match restored package $version."
            }
        }

        $lines.Add("$id $version")
        $packageKey = "$id/$version"
        $fallback = $upstreamLicenses[$packageKey]
        if (!$fallback) {
            $pattern = $upstreamLicenses.Keys | Where-Object { $packageKey -like $_ } | Select-Object -First 1
            if ($pattern) {
                $fallback = $upstreamLicenses[$pattern]
            }
        }
        if (!$fallback) {
            $lines.Add("https://www.nuget.org/packages/$id/$version")
            $manifest = Get-ChildItem -LiteralPath $packagePath -Filter '*.nuspec' -File | Select-Object -First 1
            if ($manifest) {
                $metadata = ([xml](Get-Content -LiteralPath $manifest.FullName -Raw)).package.metadata
                $source = $metadata.SelectSingleNode("*[local-name()='repository']")
                $terms = $metadata.SelectSingleNode("*[local-name()='licenseUrl']")
                if ($null -ne $source -and $source.GetAttribute('url')) {
                    $url = $source.GetAttribute('url')
                    $commit = $source.GetAttribute('commit')
                    if ($url.StartsWith('https://github.com/', [StringComparison]::OrdinalIgnoreCase) -and
                        $commit -match '^[0-9a-f]{40}$') {
                        $url = "$($url.TrimEnd('/'))/tree/$commit"
                    }
                    $lines.Add($url)
                }
                if ($null -ne $terms -and $terms.InnerText) {
                    $lines.Add($terms.InnerText)
                }
            }
        }

        if ($fallback) {
            $lines.Add($fallback.Source)
            foreach ($name in $fallback.Files) {
                if (!(Test-Path -LiteralPath (Join-Path $licenses $name) -PathType Leaf)) {
                    throw "Missing upstream license $name for $id $version."
                }
                $lines.Add("  licenses/$name")
            }
        }

        $included = 0
        foreach ($notice in Get-ChildItem -LiteralPath $packagePath -File -Recurse) {
            if ($notice.Name -notmatch '^(licen[cs]e|copying|notice|third[._ -]?party[._ -]?notices|copyright)(\.[\w.-]+)?$') {
                continue
            }
            $noticePath = [System.IO.Path]::GetRelativePath($packagePath, $notice.FullName)
            $bundlePath = Join-Path "$id-$version" $noticePath
            $destination = Join-Path $licenses $bundlePath
            [System.IO.Directory]::CreateDirectory((Split-Path $destination -Parent)) | Out-Null
            Copy-Item -LiteralPath $notice.FullName -Destination $destination
            $lines.Add(('  licenses/' + $bundlePath.Replace('\', '/')))
            $included++
        }
        if (!$included -and !$fallback) {
            throw "Missing redistribution notices for $id $version. Add the exact upstream terms to scripts/licenses."
        }
        $lines.Add('')
    }

    [System.IO.File]::WriteAllLines($index, $lines)
}

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$project = Join-Path $repoRoot 'src/KibboMonitor.App/KibboMonitor.App.csproj'
$assetsFile = Join-Path $repoRoot 'src/KibboMonitor.App/obj/project.assets.json'
$installerScript = Join-Path $repoRoot 'installer/KibboMonitor.iss'
$compiler = Resolve-InnoCompiler
$output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$stagingRoot = (Resolve-Path -LiteralPath (New-Item -ItemType Directory -Path $StagingDirectory -Force).FullName).ProviderPath
$run = (New-Item -ItemType Directory -Path (Join-Path $stagingRoot ('kibbo-build-' + [guid]::NewGuid().ToString('N')))).FullName
$payload = Join-Path $run 'payload'
$packages = (New-Item -ItemType Directory -Path (Join-Path $run 'packages')).FullName
$setupName = 'KibboMonitor-Setup.exe'
$portableName = 'KibboMonitor-Portable.zip'
$checksumName = 'SHA256SUMS.txt'

try {
    if ($PublishedDirectory) {
        [System.IO.Directory]::CreateDirectory($payload) | Out-Null
        foreach ($entry in Get-ChildItem -LiteralPath $PublishedDirectory -Force) {
            Copy-Item -LiteralPath $entry.FullName -Destination $payload -Recurse
        }
    }
    else {
        $arguments = @(
            'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
            '--output', $payload, '-p:PublishTrimmed=false', '-p:PublishSingleFile=false',
            '-p:UseAppHost=true', '-p:DebugType=None', '-p:DebugSymbols=false'
        )
        if ($RestoreConfigFile) {
            $config = (Resolve-Path -LiteralPath $RestoreConfigFile).ProviderPath
            $arguments += "-p:RestoreConfigFile=$config"
        }
        & $DotNetPath @arguments
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed (exit $LASTEXITCODE)."
        }
    }

    foreach ($filename in 'KibboMonitor.App.exe', 'KibboMonitor.App.dll', 'KibboMonitor.App.deps.json',
            'KibboMonitor.App.runtimeconfig.json', 'coreclr.dll', 'hostfxr.dll', 'PresentationFramework.dll') {
        if (!(Test-Path -LiteralPath (Join-Path $payload $filename) -PathType Leaf)) {
            throw "The self-contained win-x64 publish is incomplete. Missing $filename."
        }
    }
    foreach ($reserved in 'Data', 'KibboMonitor.portable') {
        if (Test-Path -LiteralPath (Join-Path $payload $reserved)) {
            throw "The publish contains $reserved. Use a clean, unlaunched publish directory."
        }
    }

    # Native renderer packages can include large debug symbols alongside their binaries.
    Get-ChildItem -LiteralPath $payload -Recurse -File -Filter '*.pdb' |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName }

    $runtime = (Get-Content -LiteralPath (Join-Path $payload 'KibboMonitor.App.runtimeconfig.json') -Raw |
        ConvertFrom-Json -AsHashtable).runtimeOptions
    $desktop = $runtime.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.WindowsDesktop.App' }
    if (!$desktop -or ($RuntimeFrameworkVersion -and $desktop.version -ne $RuntimeFrameworkVersion)) {
        throw 'The publish does not include the expected Windows Desktop Runtime.'
    }

    $binary = Join-Path $payload 'KibboMonitor.App.dll'
    $version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($binary).ProductVersion -replace '\+.*$'
    if ($version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {
        throw "Invalid installer version in application assembly: $version"
    }

    Copy-ReleaseNotices -Payload $payload -AssetsFile $assetsFile -RepoRoot $repoRoot
    & $compiler '/Qp' "/DAppVersion=$version" "/DPublishDir=$payload" "/DOutputDir=$packages" $installerScript
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $packages $setupName) -PathType Leaf)) {
        throw "Inno Setup did not produce $setupName (exit $LASTEXITCODE)."
    }

    [System.IO.File]::WriteAllText((Join-Path $payload 'KibboMonitor.portable'), '')
    [System.IO.Compression.ZipFile]::CreateFromDirectory($payload, (Join-Path $packages $portableName),
        [System.IO.Compression.CompressionLevel]::Optimal, $false)

    $hashes = foreach ($name in $setupName, $portableName) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $packages $name) -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $name"
    }
    [System.IO.File]::WriteAllLines((Join-Path $packages $checksumName), [string[]]$hashes)

    foreach ($name in $setupName, $portableName, $checksumName) {
        $destination = Join-Path $output $name
        [System.IO.File]::Move((Join-Path $packages $name), $destination, $true)
        Write-Output $destination
    }
}
finally {
    $resolvedRun = (Resolve-Path -LiteralPath $run).ProviderPath
    $rootPrefix = [System.IO.Path]::TrimEndingDirectorySeparator($stagingRoot) + [System.IO.Path]::DirectorySeparatorChar
    if ($resolvedRun.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path $resolvedRun -Leaf) -match '^kibbo-build-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolvedRun -Recurse -Force
    }
}
