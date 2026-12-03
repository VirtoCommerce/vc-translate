# vc-translate

`vc-translate` is a command-line tool for translating a Virto Commerce catalog in Excel. It exports product names, descriptions and multilanguage properties to a workbook. Translators fill in one column per language. The tool then imports the translations back with safe merge rules:

- An empty cell keeps the current value; `[DELETE]` removes it.
- Rows whose source text changed since the export are rejected.
- A dry run shows every change before anything is written.

For a step-by-step guide for administrators, catalog managers and translators, see the [user manual](docs/user-manual.md) (also as a single [HTML page](docs/user-manual.html) to send or print). To try it on a local platform with ready-made workbooks, see the [demo guide](demo/README.md).

Story: [VCST-6666](https://virtocommerce.atlassian.net/browse/VCST-6666). Plan: [docs/VCST-6666-development-plan.md](docs/VCST-6666-development-plan.md).

## Install

**As a .NET tool** (needs the .NET 8 or later runtime):

```bash
dotnet tool install -g VirtoCommerce.Translate
vc-translate --version
```

Update with `dotnet tool update -g VirtoCommerce.Translate`. To install a build that isn't on a feed, use `dotnet tool install -g VirtoCommerce.Translate --add-source <folder with the .nupkg>`.

**With Docker** (no .NET needed). Build the image from this repository:

```bash
docker build -t vc-translate .
docker run --rm -e VC_URL -e VC_API_KEY -v "$PWD:/work" vc-translate export --catalog "B2B Demo Catalog"
```

In the container:
- The key comes from `VC_API_KEY`. There is no OS credential store, so `login` doesn't apply.
- Workbooks are read from and written to `/work`, so mount the folder that holds them there.
- On Linux, add `--user "$(id -u):$(id -g)"` so the files written to the mounted folder belong to you.
- Add `-it` to see the progress bar and to stop a run with Ctrl+C.

**From source:** run `dotnet run --project src/vc-translate -- <command>`; see [Development](#development).

## Before you start

- **Platform:** tested with Virto Commerce platform 3.1096 and Catalog module 3.1051 on PostgreSQL.
- **Catalog languages:** the target languages must already be languages of the catalog (Catalog > catalog > Languages). The default language is the source and is never written.
- **API key:** in the back office, open Security > Users > (user) > API keys.
  - Export needs `catalog:read`.
  - Import needs `catalog:update`, plus `catalog:read`.
  - A dry run needs only `catalog:read`.
  - Administrators have every permission.
- **Storefront:** imported texts reach the storefront through the search index. The setting `Catalog.Search.EventBasedIndexation.Enable` (Settings > Catalog > Search; on by default) re-indexes each saved product within seconds. If it is off, run indexing after the import.

## Translating a catalog, end to end

**1. Sign in once.** `login` checks the key and saves it in the OS credential store for that URL. In CI, set `VC_URL` and `VC_API_KEY` instead.

```bash
vc-translate login --url https://admin.example.com
```

**2. Find the catalog and categories.**

```bash
vc-translate catalogs                                  # id, name, default and other languages
vc-translate categories --catalog "B2B Demo Catalog"   # tree with path, code and id
```

**3. Export.** You get one workbook with a column per target language.

```bash
vc-translate export --catalog "B2B Demo Catalog" --category "Car, SUV and Van" --include-subcategories --include-variations
# Selected 87 products (12 variations) from B2B Demo Catalog.
# Wrote 412 rows (de-DE, fr-FR) to B2B-Demo-Catalog_06f59_20261116-0946.xlsx
```

The workbook has three sheets:
- **Translations:** one row per product and field. The grey columns are context. Translators type only in the white `Translation: <lang>` columns.
- **Instructions:** the rules below, in short, for the translator.
- **Export Info:** the catalog, URL and selection. Import uses it to check the file.

Use `--status missing` to export only rows that still need a translation.

**4. Translate.** Send the workbook to the translators. The rules for them:

| In a translation cell | Import does |
| --- | --- |
| Text | Writes it, unless it equals the current value |
| Empty | Keeps the current value |
| `[DELETE]` | Removes the current value; other languages are not touched |

Translators also need to know:
- Columns and sheets must stay as they are.
- Description HTML must use the allowed tags.
- Text starting with `=`, `+`, `-` or `@` stays text.

**5. Dry run.** It writes only `<file>.results.xlsx` and changes nothing in the catalog.

```bash
vc-translate import B2B-Demo-Catalog_06f59_20261116-0946.xlsx --dry-run
#   de-DE: 23 Applied, 3 Unchanged, 1 Deleted
# Dry run: 9 product(s) would be saved; nothing was written.
```

The results workbook repeats every row with `Action: <lang>` and `Message: <lang>` columns, and adds a Summary sheet. Read the Error and Stale rows (see [What the actions mean](#what-the-actions-mean)), fix the file if needed, and run the dry run again.

**6. Import.**

```bash
vc-translate import B2B-Demo-Catalog_06f59_20261116-0946.xlsx
#   de-DE: 23 Applied, 3 Unchanged, 1 Deleted
# Saved 9 product(s).
```

How the import works:
- Products are read fresh, merged and saved in batches.
- A product changed in the back office during the import is reported as an Error, not overwritten.
- Importing the same file again changes nothing.
- If the run is interrupted, run the same command with `--resume` (see [Interrupted imports](#interrupted-imports)).

**7. Check the storefront** once the products are indexed.

## What the actions mean

| Action | Meaning | What to do |
| --- | --- | --- |
| Applied | The translation was written (in a dry run: would be written) | — |
| Deleted | `[DELETE]` removed the value | — |
| Unchanged | Empty cell, same text as now, or nothing to delete | — |
| Skipped | The field can't be written here: not translatable, or inherited by a variation from its main product | Translate it on the main product |
| Stale | The source text changed after the export, or the target was edited in the catalog after the export | Check the translation, then re-export, or import with `--accept-stale` |
| Error | Something else is wrong (see below) | Fix the row or the catalog, then import again |

Causes of Error:
- an unknown product code or field;
- a duplicate row;
- a language that isn't in the catalog;
- description HTML outside the allow-list;
- a missing Source Digest;
- a list value that would leave a gap or move later values (see [What is exported](#what-is-exported));
- a failed save, for example when the product changed during the import.

Exit codes: `0` everything applied, unchanged or skipped; `2` some rows are Error or Stale; `1` the command failed (message on stderr).

## Command reference

### export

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
| `--format xlsx\|csv` | Default `xlsx`. CSV is UTF-8 with BOM, comma-separated, and has no Export Info |
| `-o, --output <file or folder>` | Default `<catalog>_<yyyyMMdd-HHmm>.xlsx` in the current folder |
| `--force` | Overwrite existing output files |
| `--verbose` | Also write `<output>.log` with every request and the selection |

### import

| Option | Meaning |
| --- | --- |
| `<file>` | The translated `.xlsx` or `.csv` |
| `--dry-run` | Write only `<file>.results.xlsx`; change nothing |
| `--accept-stale` | Apply Stale rows anyway; each override is listed on stderr and in the log |
| `--catalog <id or name>` | Required for CSV; for XLSX it must match the file's Export Info |
| `--resume` | Continue an interrupted import from `<file>.checkpoint.json` |
| `--batch-size <1–200>` | Products read and saved per batch. Default 20 |
| `--verbose` | Also write `<file>.log` with every request, batch and row decision |

### Other commands

| Command | Does |
| --- | --- |
| `login [--url] [--api-key-stdin]` | Check a key and save it for the URL (prompts, or reads stdin) |
| `logout [--url]` | Remove the saved key |
| `catalogs` | List catalogs with their languages |
| `categories --catalog <id or name>` | Print the category tree with paths, codes and ids |

Every command that talks to the platform takes `--url`.

## Details

### Connection and keys

- **Where the URL comes from:** `--url`, then `VC_URL`, then the URL saved by `login`.
- **Where the key comes from:** `VC_API_KEY`, then the OS credential store.
- **Where the key is kept:** `login` stores it in Windows Credential Manager, the macOS Keychain or Linux libsecret, per platform URL.
- **Linux without a desktop keyring:** set `GCM_CREDENTIAL_STORE` (for example `gpg` or `cache`; see Git Credential Manager's docs), or use the environment variables.
- **Saved URL:** it goes to `settings.json` in the user's application-data folder. `VC_TRANSLATE_HOME` changes that folder.
- **The key is never written to files, logs or messages.** A plain `http://` URL gives a warning, because the key would travel unencrypted.
- **CI without a prompt:** `echo "$KEY" | vc-translate login --url https://admin.example.com --api-key-stdin`, or just set the two variables.

### Interrupted imports

- **Checkpoint:** after each saved batch, the import records the finished products in `<file>.checkpoint.json`. The checkpoint is tied to the file by SHA-256.
- **Resuming:** if the run stops (a network failure, Ctrl+C, a crash), run the same command with `--resume`. Finished products are neither read nor saved again, and the results workbook still covers the whole file.
- **While a checkpoint exists:** a run without `--resume` refuses to start. Delete the checkpoint to start over; rows already saved then come out Unchanged.
- **Edited file:** it can't resume.
- **Cleanup:** the checkpoint is deleted when the import finishes. Dry runs never write one.

### Progress and logs

- **Progress:** long runs show progress and the time left on stderr. On a terminal the line is redrawn in place. When stderr is redirected, a line is printed every 10 %, and only for 100 products or more.
- **`--verbose` log:** every request and retry, every batch and every row decision, including each `--accept-stale` override. Import writes `<file>.log`; export writes `<output>.log`. The log is appended to and flushed on every line.

### What is exported

- **Names:** the product name, plus the localized names for each language.
- **Descriptions:** one row per description type (`description:FullReview`, `description:QuickReview`…).
- **Properties:** only multilanguage, non-dictionary properties.
  - A multivalue property gets one row per value (`property:Features[2]`).
  - `[n]` is the n-th value of each language, in the order the platform returns them (sorted by value id). New values are created with ids that keep the order of the file, so `[2]` stays `[2]` on the next export (see F10 in [spikes/FINDINGS.md](spikes/FINDINGS.md)).
  - Each language's values must stay in step with the source: import rejects filling `[3]` while `[2]` has no value in that language, and deleting `[1]` while `[2]` stays (the later values would move up and pair with other source texts). Translate every value, and delete from the last one.
- **Hidden columns:** Source Digest, and a Target Digest per language. Import uses them to report a row Stale when the English text, or the translation in the catalog, changed after the export. Files exported before the Target Digest columns existed still import; only the second check is skipped.
- **Variations:** values a variation inherits from its main product aren't exported; they are translated on the main product.
- **Cell size:** an Excel cell holds at most 32,767 characters. Export stops with a message if a text is longer; use `--format csv` for such catalogs.

### Known platform issues the tool works around

- **F1:** the per-language product PATCH endpoint deletes the other languages, so the tool never uses it.
- **F8:** saving a product that has variations fails with a duplicate-key error unless the patch also sends `replace /variations null`. Every patch includes it.
- **F10:** the platform returns property values sorted by id, and values created in one save get ids in random order. The tool gives new values ids that sort in file order.

Details: [spikes/FINDINGS.md](spikes/FINDINGS.md).

## Troubleshooting

| Message | Cause and fix |
| --- | --- |
| `No platform URL` / `No API key` | Run `login`, or set `VC_URL` and `VC_API_KEY` |
| `The API key was not accepted` | The key is wrong or was revoked; create a new one and run `login` again |
| `lacks the catalog:update permission; nothing was written` | Give the key's user a role with `catalog:update`, or use `--dry-run` |
| `The OS credential store isn't available` | Linux without a keyring: use the environment variables or `GCM_CREDENTIAL_STORE` |
| `... already exists. Use --force` | Choose another `--output` or add `--force` |
| `... characters don't fit in an Excel cell` | Export with `--format csv` |
| `The file was exported from catalog X, not Y` | Pass the right `--catalog`, or import into the catalog the file came from |
| `... is left from an interrupted import` | Add `--resume`, or delete the checkpoint to start over |
| Many Stale rows | The catalog changed after the export. Re-export and copy the translations over, or review and use `--accept-stale` |
| Error "the product changed in the catalog while importing" | Someone edited the product during the import. Run the import again; finished rows come out Unchanged |
| Error "Probably saved" / "Maybe not saved" | The platform didn't answer a save in time, so the outcome is unknown. Run the import again: saved rows come out Unchanged |
| `... isn't UTF-8 text` | The CSV was saved by Excel as plain "CSV (Comma delimited)". Save it as "CSV UTF-8 (Comma delimited)". Semicolon-separated files are fine |

For anything else, run again with `--verbose` and look at the log.

## Development

| Project | Purpose |
| --- | --- |
| `src/VirtoCommerce.CatalogTranslation.Core` | Field keys, source digest, merge rules BR-1…BR-9, HTML allow-list, formula guard |
| `src/VirtoCommerce.CatalogTranslation.Client` | REST client (retries, bounded parallelism), catalog and product reader, patch builder, importer |
| `src/VirtoCommerce.CatalogTranslation.Files` | XLSX and CSV workbooks, import file reader, results workbook |
| `src/vc-translate` | The `vc-translate` .NET tool (package `VirtoCommerce.Translate`) |
| `spikes/` | Phase 0 API probes against a local platform |

```bash
dotnet build VcTranslate.slnx
dotnet test VcTranslate.slnx
dotnet pack src/vc-translate/vc-translate.csproj -c Release -o artifacts     # the tool package
docker build -t vc-translate .
```

### End-to-end tests

`tests/VirtoCommerce.CatalogTranslation.E2E.Tests` runs the CLI against a real platform and checks the acceptance criteria:
- **AC5:** a dry run changes nothing.
- **AC6 and AC8:** import merges, and `[DELETE]` removes one language only. Importing the same file again saves nothing.
- **AC7:** a source text changed after export makes its row Stale.
- **AC9:** a key without `catalog:update` writes nothing.
- **AC11:** the storefront's xAPI shows the translation.
- **AC10** (only with `VC_E2E_PERF=1`): 10,000 products in 3 languages.

The tests are skipped unless `VC_E2E_URL` and `VC_E2E_API_KEY` are set. They change the seeded catalog `vcst6666-test`, and they create a store, a USD currency and a read-only user. **Use a disposable test platform only.**

```powershell
spikes/seed-test-catalog.ps1 -Force
$env:VC_E2E_URL = 'http://localhost:10646'; $env:VC_E2E_API_KEY = '<admin key>'
dotnet test tests/VirtoCommerce.CatalogTranslation.E2E.Tests --logger "console;verbosity=detailed"
```

The exports, results workbooks and logs of each run stay in `%TEMP%\vc-translate-e2e\<run>`.

CI (`.github/workflows/ci.yml`) builds and tests on Windows, macOS and Linux. It uploads the tool package, and builds and smoke-tests the Docker image.

### Local platform

`env/setup-local-platform.ps1 -PgBin <PostgreSQL bin folder>` builds an isolated platform under `C:\vc-translate-env`:
- its own PostgreSQL cluster on port 5433;
- the platform on http://localhost:10646;
- an API key in the git-ignored `spikes/.vc-local.env`;
- the seeded test catalog `vcst6666-test`;
- the Vue back office (module `VirtoCommerce.AdminShell`) at the same URL. Since platform 3.1095 the back office is a separate module.

`env/start-platform.ps1` and `env/stop-platform.ps1` start and stop it. `spikes/seed-test-catalog.ps1 -Force` resets the test catalog.
