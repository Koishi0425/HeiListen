#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Tag,
    [switch]$PackageOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Always package an empty staging directory. Never zip the user's working copy.
$project = Join-Path $PSScriptRoot 'src\Desktop\Desktop.csproj'
$version = ([xml](Get-Content -Raw -Encoding UTF8 -LiteralPath $project)).Project.PropertyGroup.Version
if ($Tag) {
    if ($Tag -cnotmatch '^v(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$') {
        throw 'A stable version tag such as v1.1.0 is required.'
    }
    $version = $Tag.Substring(1)
}
$release = Join-Path $PSScriptRoot 'dist\release'
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$stage = Join-Path $artifacts ('package-' + [guid]::NewGuid().ToString('N'))

function Add-RuntimeNotices([string]$Directory) {
    # Use the runtime packs selected by the SDK, including their exact patch version.
    $config = Get-Content -LiteralPath (Join-Path $Directory '黑听助手.runtimeconfig.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $assets = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src\Desktop\obj\project.assets.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $licenses = Join-Path $Directory 'licenses'
    New-Item -ItemType Directory -Path $licenses | Out-Null
    foreach ($framework in $config.runtimeOptions.includedFrameworks) {
        $id = $framework.name.ToLowerInvariant() + '.runtime.win-x64'
        $pack = $assets.packageFolders.PSObject.Properties.Name |
            ForEach-Object { Join-Path $_ "$id\$($framework.version)" } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (!$pack) { throw "Runtime package missing: $id $($framework.version)" }
        $notices = Get-ChildItem -LiteralPath $pack -File | Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)(\.txt)?$' }
        if (!$notices) { throw "Runtime notices missing: $id" }
        foreach ($notice in $notices) {
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenses "$id-$($notice.Name)")
        }
    }
}

function Test-HeiListenPackage([string]$Exe) {
    # A successful run loads the packaged native libraries and decodes silence.
    $app = Start-Process -FilePath $Exe -ArgumentList '--self-test' -PassThru -WindowStyle Hidden
    if (!$app.WaitForExit(60000)) {
        $app.Kill()
        throw "Self-test timed out: $Exe"
    }
    if ($app.ExitCode -ne 0) { throw "Self-test failed with exit code $($app.ExitCode): $Exe" }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    $model = 'models\zh-14m'
    $required = @('tokens.txt', 'encoder-epoch-99-avg-1.int8.onnx', 'decoder-epoch-99-avg-1.int8.onnx', 'joiner-epoch-99-avg-1.int8.onnx')
    if ($required | Where-Object { !(Test-Path -LiteralPath (Join-Path $model $_) -PathType Leaf) }) {
        & "$PSScriptRoot\tools\speech\Get-Model.ps1"
    }
    New-Item -ItemType Directory -Path $release, $stage -Force | Out-Null
    $sums = @()
    foreach ($variant in @('full', 'lite')) {
        $output = Join-Path $stage $variant
        $full = $variant -eq 'full'
        $launcher = !$full -and !$PackageOnly
        $file = if ($full) { 'HeiListen-win-x64.zip' } else { 'HeiListen-win-x64-lite.zip' }
        Write-Host "Building HeiListen $version ($variant)"
        $options = @("-p:SelfContained=$full", "-p:Version=$version", "-p:CreateRootLauncher=$launcher",
                     '-p:DebugType=None', '-p:DebugSymbols=false')
        dotnet publish $project -c Release -r win-x64 -o $output --nologo @options
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $variant" }
        # Project references may bring symbols from an earlier solution build.
        Get-ChildItem -LiteralPath $output -File -Filter '*.pdb' -Recurse | Remove-Item -Force
        if ($full) { Add-RuntimeNotices $output }
        $modelPath = Join-Path $output $model
        $notices = @('NOTICE.txt', 'LICENSE-Apache-2.0.txt', 'LICENSE-onnxruntime.txt', 'ThirdPartyNotices-onnxruntime.txt')
        foreach ($item in ($required + $notices)) {
            if (!(Test-Path -LiteralPath (Join-Path $modelPath $item) -PathType Leaf)) { throw "Missing $item" }
        }
        if ((Get-ChildItem -LiteralPath $modelPath -File).Count -ne ($required.Count + $notices.Count)) {
            throw 'Unexpected files in model directory.'
        }
        if ($full -ne (Test-Path -LiteralPath (Join-Path $output 'coreclr.dll'))) { throw 'Wrong runtime variant.' }
        $exe = Join-Path $output '黑听助手.exe'
        if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -ne "$version.0") { throw 'Version mismatch.' }
        $zip = Join-Path $stage $file
        [IO.Compression.ZipFile]::CreateFromDirectory($output, $zip, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
        $unpacked = Join-Path $stage "$variant 解压验证"
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unpacked)
        if (Get-ChildItem -LiteralPath $unpacked -File -Recurse | Where-Object { $_.Extension -in '.wav', '.pdb', '.log', '.tmp', '.cs', '.ps1' }) {
            throw "Unexpected test or development files in $file"
        }
        Test-HeiListenPackage (Join-Path $unpacked '黑听助手.exe')
        if ($launcher) {
            $local = Join-Path $PSScriptRoot 'dist\win-x64'
            New-Item -ItemType Directory -Path $local -Force | Out-Null
            Get-ChildItem -LiteralPath $output | Copy-Item -Destination $local -Recurse -Force
            Test-HeiListenPackage (Join-Path $PSScriptRoot '黑听助手.exe')
        }
        $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        $sums += "$hash  $file"
    }
    [IO.File]::WriteAllText((Join-Path $stage 'SHA256SUMS.txt'), ($sums -join [char]10) + [char]10, [Text.Encoding]::ASCII)
    Get-ChildItem -LiteralPath $stage -File | Copy-Item -Destination $release -Force
    Write-Output "HeiListen $version packages: $release"
    Write-Output $sums
} finally {
    Pop-Location
    if ((Test-Path -LiteralPath $stage) -and
        (Split-Path -Parent (Resolve-Path -LiteralPath $stage).Path) -eq $artifacts -and
        (Split-Path -Leaf $stage) -match '^package-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
