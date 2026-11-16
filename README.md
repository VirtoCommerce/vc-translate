# vc-translate

Command-line tool that exports Virto Commerce catalog product texts (names, descriptions, multilanguage properties) to an Excel workbook for translators, and imports the translations back with safe merge rules: empty cell keeps, `[DELETE]` clears, stale rows rejected, dry run first.

Story: [VCST-6666](https://virtocommerce.atlassian.net/browse/VCST-6666). Plan: [docs/VCST-6666-development-plan.md](docs/VCST-6666-development-plan.md).

> Status: Phase 5 done. All commands work: `login`, `logout`, `catalogs`, `categories`, `export`, `import`, with resume, progress and `--verbose` logs. Next: packaging and docs (Phase 6).

## Usage

```bash
vc-translate login --url https://admin.example.com     # prompts for the API key, checks it, saves it
vc-translate catalogs                                  # id, name, default and other languages
vc-translate categories --catalog "B2B Demo Catalog"   # tree with path, code and id (what --category accepts)
vc-translate export --catalog "B2B Demo Catalog" --category "Car, SUV and Van" --include-subcategories --include-variations
vc-translate import B2B-Demo-Catalog_06f59_20261103-0946_translated.xlsx --dry-run   # writes only <file>.results.xlsx
vc-translate import B2B-Demo-Catalog_06f59_20261103-0946_translated.xlsx
vc-translate logout
```

### Export options

| Option | Meaning |
| --- | --- |
| `--catalog <id or name>` | Required. The whole catalog when nothing else is selected |
| `--category <id, code or path>` | Repeatable. Products directly in these categories |
| `--include-subcategories` | Also products in all their child categories |
| `--include-variations` | Add variation rows under each main product (only values the variation owns) |
| `--sku <code>`, `--sku-file <file>` | Specific products, added to the category selection. Unknown codes are listed as warnings |
| `--exclude-category <id, code or path>` | Leave out products of these categories and their sub-categories |
| `--languages de-DE,fr-FR` | Target languages. Default: all non-default catalog languages |
| `--fields name,description,properties` | Field groups. Default: all |
| `--status missing` | Only rows with an empty target in at least one selected language |
| `--split-by-language` | One workbook per language |
| `--format xlsx\|csv` | Default `xlsx`. CSV is UTF-8 with BOM, comma-separated |
| `-o, --output <file or folder>` | Default `<catalog>_<yyyyMMdd-HHmm>.xlsx` in the current folder; `--force` overwrites |
| `--verbose` | Also write `<output>.log` with every request and the selection |

The workbook has three sheets: **Translations** (translators fill only the white `Translation: <lang>` columns), **Instructions** and **Export Info**.
### Import

`import <file>` reads the workbook (or a CSV with `--catalog`), checks the catalog against the file's Export Info, and stops before writing anything if the key lacks `catalog:update` (a `--dry-run` only needs `catalog:read`).
Products are processed in batches of 20 (`--batch-size`): each batch is read fresh, merged with rules BR-1…BR-9 (empty cell keeps, `[DELETE]` removes, a source changed since export is `Stale` unless `--accept-stale`), and saved with one JSON Patch per product.
Every patch pins what it read with JSON Patch `test` operations, so a product edited in the back office during the import is reported as an error instead of being overwritten. Products with nothing to change are not saved, so importing the same file twice changes nothing.
`<file>.results.xlsx` lists every row with `Action: <lang>` (Applied, Unchanged, Deleted, Stale, Error, Skipped) and `Message: <lang>`, plus a Summary sheet. Exit code 0: all rows applied, unchanged or skipped; 2: some rows rejected; 1: fatal error.

**Interrupted imports.** After each saved batch the import records the finished products in `<file>.checkpoint.json` (tied to the file by SHA-256). If the run stops (network failure, Ctrl+C, a crash), run the same command with `--resume`: finished products are neither read nor saved again, and the results workbook still covers the whole file. Without `--resume` the import refuses to start while a checkpoint exists; delete it to start over (rows already saved then come out `Unchanged`). An edited file can't resume. The checkpoint is deleted when the import finishes; dry runs never write one.

**Progress and logs.** Long runs show progress with the time left on stderr (redrawn in place on a terminal, a line every 10 % when redirected, for 100 products or more). `--verbose` writes a log with every request and retry, every batch and every row decision, including each `--accept-stale` override: `<file>.log` for import, `<output>.log` for export. The log is appended to, flushed per line, and never contains the API key.

Only multilanguage, non-dictionary properties are exported; a multivalue property gets one row per value (`property:Features[2]`), pairing languages by the order the platform returns the values.

- **API key:** create one in the back office under Security > Users > (user) > API keys. Export needs `catalog:read`, import needs `catalog:update`.
- **Where the key is kept:** `login` saves it in the OS credential store (Windows Credential Manager, macOS Keychain, Linux libsecret) per platform URL. The URL itself goes to `settings.json` in the user's application-data folder (`VC_TRANSLATE_HOME` overrides the folder). The key is never written to files or logs.
- **CI:** set `VC_URL` and `VC_API_KEY` instead of logging in, or pipe the key: `echo "$KEY" | vc-translate login --url ... --api-key-stdin`.
- **Precedence:** URL from `--url`, then `VC_URL`, then the saved URL. Key from `VC_API_KEY`, then the credential store.
- **Linux without a desktop keyring:** set `GCM_CREDENTIAL_STORE` (for example `gpg` or `cache`, see Git Credential Manager's docs) or use the environment variables.
- **Exit codes:** 0 success, 1 fatal error (message on stderr); `import` also returns 2 when some rows were rejected.

## Layout

| Project | Purpose |
| --- | --- |
| `src/VirtoCommerce.CatalogTranslation.Core` | Field keys, source digest, merge rules BR-1…BR-9, HTML allow-list, formula guard |
| `src/VirtoCommerce.CatalogTranslation.Client` | REST client: retries, bounded parallelism, catalog and category reader, permission probe |
| `src/VirtoCommerce.CatalogTranslation.Files` | XLSX and CSV workbooks |
| `src/vc-translate` | The `vc-translate` .NET global tool |
| `spikes/` | Phase 0 API probes against a local platform |

## Build

```bash
dotnet build VcTranslate.slnx
dotnet test VcTranslate.slnx
```

## Local platform for development

`env/setup-local-platform.ps1 -PgBin <PostgreSQL bin folder>` builds an isolated platform under `C:\vc-translate-env`. It includes its own PostgreSQL cluster on port 5433, the platform on http://localhost:10646, an API key in the git-ignored `spikes/.vc-local.env`, and the seeded test catalog `vcst6666-test`.
Use `env/start-platform.ps1` and `env/stop-platform.ps1` to start and stop it.

## Phase 0 spikes

See [spikes/README.md](spikes/README.md). Results: [spikes/FINDINGS.md](spikes/FINDINGS.md).
