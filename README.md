# vc-translate

Command-line tool that exports Virto Commerce catalog product texts (names, descriptions, multilanguage properties) to an Excel workbook for translators, and imports the translations back with safe merge rules: empty cell keeps, `[DELETE]` clears, stale rows rejected, dry run first.

Story: [VCST-6666](https://virtocommerce.atlassian.net/browse/VCST-6666). Plan: [docs/VCST-6666-development-plan.md](docs/VCST-6666-development-plan.md).

> Status: Phase 1 done (Core library: field keys, source digest, merge rules BR-1…BR-9, HTML allow-list, formula guard). No commands work yet.

## Layout

| Project | Purpose |
| --- | --- |
| `src/VirtoCommerce.CatalogTranslation.Core` | Field keys, source digest, merge rules BR-1…BR-9, HTML allow-list, formula guard |
| `src/VirtoCommerce.CatalogTranslation.Client` | REST client for the Catalog module |
| `src/VirtoCommerce.CatalogTranslation.Files` | XLSX and CSV workbooks |
| `src/vc-translate` | The `vc-translate` .NET global tool |
| `spikes/` | Phase 0 API probes against a local platform |

## Build

```bash
dotnet build VcTranslate.slnx
dotnet test VcTranslate.slnx
```

## Local platform for development

`env/setup-local-platform.ps1 -PgBin <PostgreSQL bin folder>` builds an isolated platform under `C:c-translate-env`. It includes its own PostgreSQL cluster on port 5433, the platform on http://localhost:10646, an API key in the git-ignored `spikes/.vc-local.env`, and the seeded test catalog `vcst6666-test`.
Use `env/start-platform.ps1` and `env/stop-platform.ps1` to start and stop it.

## Phase 0 spikes

See [spikes/README.md](spikes/README.md). Results: [spikes/FINDINGS.md](spikes/FINDINGS.md).
