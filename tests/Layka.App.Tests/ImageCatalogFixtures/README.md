# Public image model catalogs

These snapshots come from anonymous HTTPS GET responses on 2026-12-25. The tests use every row in its original order, including repeated IDs, non-image models and models without capability metadata.

| Source | Rows | SHA-256 of original response |
| --- | ---: | --- |
| [AI/ML API](https://api.aimlapi.com/v1/models) | 1511 | `4638D38C744CA8E833963F2F00A132564AF039D7023422439DB6C82417EB2849` |
| [DeepInfra](https://api.deepinfra.com/v1/openai/models) | 166 | `20B314FD2869A2DFB0A45B4946DC972CF53F8EC0F4219237DF1C69020B0EBB2F` |
| [OpenRouter](https://openrouter.ai/api/v1/images/models) | 70 | `0689E68A0B2FE5CB00F54B9B4A68400A2D498950E07E93EEFCCA172721AABCA9` |
| [Polza AI](https://polza.ai/api/v1/models) | 378 | `AFCF568FB5F762D7D6C2611C6895B0D37DE3C08773E425A49C788FD3D8CAE57C` |
| [VseGPT](https://api.vsegpt.ru/v1/models) | 437 | `001FCEB2691CD21F4EB1F62AF5081C8428E2EE6B10F2B979BB3B6A3686B72BA2` |

## Replay and update

The default test run is offline. `ImageCatalogContractTests` passes the checked-in JSON through an HTTP handler to the same catalog reader, capability resolver and model suggestions used by both configuration screens. `ImageServiceAdapterTests` checks HTTP contracts with local responses. Neither test submits a paid job.

For a new snapshot, save all five public responses in a separate folder as `<hostname>.json`. Use PowerShell 7 from the repository root. The projection keeps the fields listed in [Project.ps1](Project.ps1) without converting IDs, modalities or endpoint names. Review schema changes before accepting an update. Keep the row counts and checksums above in sync.

```powershell
$env:LAYKA_PUBLIC_IMAGE_CATALOGS = (Resolve-Path artifacts/catalog-refresh).Path
./tests/Layka.App.Tests/ImageCatalogFixtures/Project.ps1 -CatalogDirectory $env:LAYKA_PUBLIC_IMAGE_CATALOGS
dotnet build tests/Layka.App.Tests -c Release
dotnet vstest tests/Layka.App.Tests/bin/Release/net10.0/Layka.App.Tests.dll --TestCaseFilter:FullyQualifiedName~ImageCatalogContractTests
```

With the variable set, the tests also replay the unmodified responses and compare every ID, both modalities and the inferred and confirmed roles against the projection. A mismatch can indicate a new service field that the projection should retain. Service descriptions, credentials, prices and account-specific data do not belong in the test repository.

An operation declared by a model may still require a subscription or project permission. A namespace hint alone is excluded from automatic recommendations.
