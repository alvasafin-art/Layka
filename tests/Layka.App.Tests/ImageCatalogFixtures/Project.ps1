param([Parameter(Mandatory)][string]$CatalogDirectory)
# Local snapshots only. Keep wire fields and row order, discard descriptions,
# external URLs, rates, logos and identifying account data.
$ErrorActionPreference = 'Stop'
foreach ($name in 'api.aimlapi.com','api.deepinfra.com','api.vsegpt.ru','openrouter.ai','polza.ai') {
    $file = Join-Path $CatalogDirectory "$name.json"
    $json = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json -AsHashtable -Depth 80
    $lines = foreach ($row in $json.data) {
        $item = [ordered]@{}
        foreach ($field in 'id','type','input_modalities','output_modalities','architecture','supported_parameters','endpoints','operations','supported_endpoint_types') {
            if ($row.Contains($field)) { $item[$field] = $row[$field] }
        }
        if ($row.metadata.tags) { $item.metadata = @{tags = $row.metadata.tags} }
        if ($row.parameters) {
            $item.parameters = [ordered]@{}
            foreach ($field in $row.parameters.Keys) {
                $spec = $row.parameters[$field]
                if ($spec -is [Collections.IDictionary]) { $spec.Remove("description") }
                $item.parameters[$field] = $spec
            }
        }
        $item | ConvertTo-Json -Depth 80 -Compress
    }
    if ($lines.Count -lt 1) { throw "Empty catalog $name" }
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot "$name.json"), '{"data":[' + "`n" + ($lines -join ",`n") + "`n]}`n")
}
