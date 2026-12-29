# Restore pinned runtime assets and the two speech test clips on Windows.
$ErrorActionPreference = 'Stop'
$name = 'sherpa-onnx-streaming-zipformer-zh-14M-2023-02-23'
$expected = '2CBD71B640D9C37D3784F29367333A4577B0398B62E9DEEED418170B081CBA8B'
$cache = Join-Path $PSScriptRoot '.cache'
$target = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\models\zh-14m'))
$archive = Join-Path $cache 'model.tar.bz2'
New-Item -ItemType Directory -Path $cache, $target -Force | Out-Null

if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $expected) {
    $source = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/$name.tar.bz2"
    Write-Output "Downloading $name from the sherpa-onnx release."
    curl.exe --fail --location --silent --show-error --retry 3 --connect-timeout 20 --max-time 300 --output "$archive.part" $source
    if ($LASTEXITCODE -ne 0) { throw "Download failed. $source" }
    if ((Get-FileHash -LiteralPath "$archive.part" -Algorithm SHA256).Hash -ne $expected) {
        throw 'Archive checksum mismatch. Check the model release before proceeding.'
    }
    Move-Item -LiteralPath "$archive.part" -Destination $archive -Force
}

$assets = @('encoder-epoch-99-avg-1.int8.onnx', 'decoder-epoch-99-avg-1.int8.onnx',
            'joiner-epoch-99-avg-1.int8.onnx', 'tokens.txt')
$samples = @('test_wavs/0.wav', 'test_wavs/1.wav')
$members = ($assets + $samples) | ForEach-Object { "$name/$_" }
# Use relative paths so both Windows bsdtar and GNU tar work in a checkout
# with spaces, non-ASCII characters, or a drive letter.
Push-Location -LiteralPath $cache
try {
    tar.exe -xf model.tar.bz2 --strip-components=1 @members
    if ($LASTEXITCODE -ne 0) { throw 'Model extraction failed.' }
} finally {
    Pop-Location
}
foreach ($file in ($assets + $samples)) {
    if ((Get-Item -LiteralPath (Join-Path $cache $file)).Length -eq 0) { throw "Empty archive member: $file" }
}
foreach ($asset in $assets) {
    $inputFile = Join-Path $cache $asset
    $outputFile = Join-Path $target $asset
    if ((Test-Path -LiteralPath $outputFile -PathType Leaf) -and
        (Get-FileHash -LiteralPath $inputFile).Hash -eq (Get-FileHash -LiteralPath $outputFile).Hash) {
        continue
    }
    Copy-Item -LiteralPath $inputFile -Destination $outputFile -Force
}
Write-Output "Restored $name to $target."
