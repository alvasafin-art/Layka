param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateDirectory($Directory).FullName

# Two published decode-only samples from the pinned libheif source. Verify the Git blob IDs.
$source = 'https://raw.githubusercontent.com/ImageMagick/heif/83b203facff83cced6776fcad00963ece4896952/examples'
foreach ($sample in @{heic='829384037820e545467a4af49aa6414c2b0f2885'; avif='c2decefeedd53b204967ec3496f109f1a2115b2c'}.GetEnumerator()) {
    $path = Join-Path $root "sample.$($sample.Key)"
    Invoke-WebRequest "$source/example.$($sample.Key)" -OutFile $path
    if ((git hash-object -- $path) -ne $sample.Value) { throw "Fixture digest mismatch: $path" }
}
Copy-Item -LiteralPath (Join-Path $root 'sample.heic') -Destination (Join-Path $root 'sample.heif')
Set-Content -LiteralPath (Join-Path $root 'sample.svg') -Encoding ascii -Value '<svg xmlns="http://www.w3.org/2000/svg" width="60" height="30"><rect x="4" y="4" width="35" height="22" fill="red"/></svg>'

# Small uncompressed TIFFs. The DNG carries synthetic 16-bit Bayer data and DNG 1.4 tags.
function Write-RasterFixture([string]$Path, [bool]$Raw) {
    $width = 128
    $height = 96
    $bytes = $width * $height * $(if ($Raw) { 2 } else { 1 })
    $tags = [Collections.Generic.List[object]]::new()
    function Add-Tag([uint16]$Id, [uint16]$Type, [uint32]$Count, [uint32]$Value) {
        $tags.Add([pscustomobject]@{ Id = $Id; Type = $Type; Count = $Count; Value = $Value })
    }
    Add-Tag 256 4 1 $width
    Add-Tag 257 4 1 $height
    Add-Tag 258 3 1 $(if ($Raw) { 16 } else { 8 })
    Add-Tag 259 3 1 1
    Add-Tag 262 3 1 $(if ($Raw) { 32803 } else { 1 })
    Add-Tag 273 4 1 0
    Add-Tag 277 3 1 1
    Add-Tag 278 4 1 $height
    Add-Tag 279 4 1 $bytes
    Add-Tag 284 3 1 1
    $camera = [Text.Encoding]::ASCII.GetBytes("Layka DNG fixture`0")
    if ($Raw) {
        Add-Tag 33421 3 2 0x00020002
        Add-Tag 33422 1 4 0x02010100
        Add-Tag 50706 1 4 0x00000401
        Add-Tag 50707 1 4 0x00000101
        Add-Tag 50708 2 $camera.Length 0
        Add-Tag 50717 4 1 4095
        Add-Tag 50721 10 9 0
        Add-Tag 50778 3 1 21
    }
    $payload = 8 + 2 + $tags.Count * 12 + 4
    if ($Raw) {
        ($tags | Where-Object Id -eq 50708).Value = $payload
        ($tags | Where-Object Id -eq 50721).Value = $payload + $camera.Length
        $payload += $camera.Length + 72
    }
    ($tags | Where-Object Id -eq 273).Value = $payload
    $writer = [IO.BinaryWriter]::new([IO.File]::Create($Path))
    try {
        $writer.Write([uint16]0x4949)
        $writer.Write([uint16]42)
        $writer.Write([uint32]8)
        $writer.Write([uint16]$tags.Count)
        foreach ($tag in $tags) {
            $writer.Write([uint16]$tag.Id)
            $writer.Write([uint16]$tag.Type)
            $writer.Write([uint32]$tag.Count)
            $writer.Write([uint32]$tag.Value)
        }
        $writer.Write([uint32]0)
        if ($Raw) {
            $writer.Write($camera)
            foreach ($coefficient in 6484, -1540, -841, -1844, 7856, 1321, -366, 1100, 4672) {
                $writer.Write([int]$coefficient)
                $writer.Write([int]10000)
            }
        }
        for ($index=0; $index -lt $width * $height; $index++) {
            if ($Raw) { $writer.Write([uint16](1024 + $index % 512)) }
            else { $writer.Write([byte]($index % 256)) }
        }
    } finally { $writer.Dispose() }
}
Write-RasterFixture (Join-Path $root 'sample.tiff') $false
Write-RasterFixture (Join-Path $root 'sample.dng') $true
