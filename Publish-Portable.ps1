param(
    [string]$DestinationDirectory = (Split-Path -Parent $PSScriptRoot),
    [string]$DotnetPath,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'HyunggaHunt.csproj'
$stage = Join-Path (Join-Path $PSScriptRoot 'obj') ('portable-' + [Guid]::NewGuid().ToString('N'))

if (-not $DotnetPath) {
    $sdk = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue
    if (-not $sdk) {
        throw 'Install the .NET 10 SDK on the build PC or pass -DotnetPath.'
    }
    $DotnetPath = $sdk.Source
}

try {
    $publishArgs = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PortableSingleFile=true', '-p:UseSharedCompilation=false', '-o', $stage)
    if ($NoRestore) {
        $publishArgs += '--no-restore'
    }
    & $DotnetPath @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Portable publish failed (exit code $LASTEXITCODE)."
    }

    $output = @(Get-ChildItem -LiteralPath $stage -Force)
    if ($output.Count -ne 1 -or $output[0].PSIsContainer -or $output[0].Name -ne 'HyunggaHunt.exe') {
        throw "The portable build must contain exactly one executable. Found: $($output.Name -join ', ')."
    }

    $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DestinationDirectory)
    [IO.Directory]::CreateDirectory($destination) | Out-Null
    $exe = Join-Path $destination 'HyunggaHunt.exe'
    Copy-Item -LiteralPath $output[0].FullName -Destination $exe -Force
    Get-Item -LiteralPath $exe | Select-Object FullName, Length
} finally {
    # This directory is created by this script, under the project's obj directory.
    if (Test-Path -LiteralPath $stage) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
        $obj = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'obj')).ProviderPath
        if ([IO.Path]::GetDirectoryName($resolvedStage) -eq $obj) {
            Remove-Item -LiteralPath $resolvedStage -Recurse -Force
        }
    }
}
