# VCST-6666 · Development plan: `vc-translate` CLI

Story: [VCST-6666](https://virtocommerce.atlassian.net/browse/VCST-6666). Catalog translation API tool: Excel export/import of product translations with category selection.
Status: REFINEMENT · Assignee: Andrey Artiomov · Parent request: VCST-6544 (Heineken) · Background: section 11 of the design artifact.

---

## 1. Findings from checking the story against `vc-module-catalog` (master)

These change the technical notes in the story. Raise them in refinement.

| # | Story says | Actual behaviour in code | Impact on the plan |
|---|---|---|---|
| F1 | Write properties with `PATCH /api/catalog/products/{productId}/{language}` | `PropertyUpdateManager.TrySetCustomProperty` sets `productProperty.Values = property.Values`, and `PropertyValueProcessor` builds that list with **only** the given language. All other language values of the property, **including the en-US source**, are removed. | **Don't use this endpoint.** Write properties with JSON Patch against a fresh read, replacing the property's full `values` list with the merged list. |
| F2 | Bulk `PATCH /api/catalog/products` | `BulkPatchProducts` returns 404 or 403 for the **whole request** if one product is missing or forbidden. Each document needs a `replace /id` op. | Small batches (about 20). If a batch fails, retry its products one at a time with `PATCH /{id}` so the failure lands on the right rows (BR-4). |
| F3 | Read with `ProductSearchCriteria` through "the catalog search REST API" | `/api/catalog/search/products` is the **indexed** search, so it lags behind the database and can miss products that aren't indexed. `ProductSearchCriteria` has no REST endpoint. | Select products with `POST /api/catalog/listentries` (`CatalogListEntrySearchCriteria`: `CatalogId`, `CategoryIds`, `SearchInChildren`, `SearchInVariations`, database-backed). Look up SKUs with `POST /api/catalog/{catalogId}/products-by-codes`. Load details with `POST /api/catalog/products/plenty`. |
| F4 | `localizedName` through JSON Patch | `LocalizedString` is a `ValueObject` with a read-only `Dictionary<string,string> Values`. The JSON Patch path format isn't documented. | Spike S1: confirm `/localizedName/values/de-DE` (add/replace/remove), or fall back to replacing `/localizedName` whole. |
| F5 | Variations: "only values the product owns" | `CatalogProduct.InheritReviews` copies the parent's reviews into a variation that has none. Properties are inherited too. | Export only values that aren't inherited (`IsInherited`). Importing into an inherited value → `Skipped` in v1. |
| F6 | BR numbering | In the story, BR-5 means dictionary properties, and the scope section also calls the variation rule "BR-5". The design artifact uses a different BR-1…BR-9 list. | Keep the story's BR-1…BR-8 as the source of truth and add the variation rule as BR-9. |
| F7 | Format | The artifact (section 5) says CSV in v1, XLSX in v1.1, one file per language. The story says XLSX by default, a wide workbook, and `--split-by-language`. | Follow the story for the CLI. |

---

## 2. Decisions needed before coding (refinement)

| Question | Recommendation |
|---|---|
| Q1. Write through the existing PATCH endpoints, or build the server-side Merge API first? | Use the existing endpoints in v1 (bulk JSON Patch only, never `/{id}/{language}`). Keep merge and digest logic in `Core` so it can move to the server later. |
| Q2. Distribution | Public GitHub repo `VirtoCommerce/vc-translate` plus NuGet global tool plus GHCR Docker image. No secrets in the repo. |
| Q3. XLIFF in v1 for Heineken's agency? | Not in v1. Ask Heineken whether their agency's CAT tool can import XLSX. Most can. |
| Q4. Performance target (AC10) | Confirm the target: 10k products × 3 languages in under 10 minutes, measured against a reference environment. |
| Q5 (new). Protect translations edited in the back office after export? | Recommended, at low cost: add a hidden `Target Digest: <lang>` column. On import, a target that changed since export → `Stale`. This is the same mechanism as BR-3. |
| Q6 (new). Variation rows with inherited values | `Skipped` with the message "inherited from parent &lt;code&gt;". Writing would create an owned copy, which is a separate decision. |

---

## 3. Solution structure

New repository, `vc-translate`. Targets `net8.0;net10.0` so the global tool runs wherever the SDK is installed.

```
src/
  VirtoCommerce.CatalogTranslation.Core      # NuGet; no HTTP, no Excel
    FieldKey (name | description:{Type} | property:{Name}[n])
    SourceDigest  (trim → NFC → \n line endings → SHA-256 → first 16 hex)
    MergeEngine   (BR-1,2,3,5,7,9 → RowAction: Apply/Unchanged/Delete/Stale/Error/Skipped)
    HtmlAllowList (BR-6, e.g. HtmlSanitizer with a fixed allow-list)
    FormulaGuard  (BR-8 escape/unescape)
    Models: TranslationRow, TranslationUnit, ExportManifest, ImportResult
  VirtoCommerce.CatalogTranslation.Client    # typed REST client
    VcApiClient (api_key header, Polly: retry with back-off on 429/5xx, honour Retry-After)
    CatalogReader  (catalogs, categories tree, listentries paging, products-by-codes, plenty)
    ProductPatchBuilder (merge result → JsonPatchDocument per product)
    ProductWriter  (batch PATCH → per-product fallback)
    PermissionProbe (GET /api/platform/security/currentuser → catalog:read/update, scoped)
  VirtoCommerce.CatalogTranslation.Files
    XlsxWorkbookWriter/Reader (ClosedXML): Translations / Instructions / Export Info
    CsvWriter/Reader (UTF-8 BOM, comma)
    ResultsWorkbookWriter
  vc-translate                                # System.CommandLine; PackAsTool
    login | catalogs | categories | export | import
tests/
  Core.Tests        (digest golden vectors, merge truth table, formula guard, HTML)
  Files.Tests       (round trip; demo files from VCST-6666 as fixtures)
  Client.Tests      (WireMock.Net: paging, 429 retry, batch 404 fallback)
  E2E (opt-in)      (local VC instance, B2B Demo Catalog)
docker/Dockerfile
.github/workflows/  (build, test, pack, publish tool + image on tag)
```

---

## 4. Work breakdown

Estimates are for one developer, in days.

### Phase 0 · Spikes and repo setup (2 d)
- **S1**: JSON Patch paths on a local instance: `localizedName` per language (add/replace/remove), `reviews` (replace content at index, add a new review `{languageCode, reviewType, content}`, remove), `properties/{i}/values` replace. Record the exact payloads.
- **S2**: `listentries` with `SearchInChildren` and `SearchInVariations`. Confirm variations come back and paging is stable (sort by id).
- **S3**: The `ItemResponseGroup` flags needed by `plenty` (info, properties, editorial reviews, outlines) and how `IsInherited` shows on variations.
- **S4**: How an API key authenticates (`api_key` header) and what `currentuser` returns for scoped permissions.
- Repo skeleton, CI, analyzers, versioning.
- **Exit:** findings F1–F5 confirmed or corrected, and the write payloads frozen.

### Phase 1 · Core library (3 d)
- `FieldKey` parse and format, including multivalue `[n]`.
- `SourceDigest`, frozen with golden vectors (the server-side core must produce the same digests later).
- `MergeEngine`, implemented as a pure function `(row, currentProductSnapshot, catalogLanguages, options) → per-language RowAction + message`.
  - BR-1: source language or unknown language → Error.
  - BR-2: empty → keep, `[DELETE]` → clear, equal → Unchanged.
  - BR-3: digest mismatch → Stale (`--accept-stale` overrides it and the override is logged).
  - BR-4, BR-5, BR-9 (inherited → Skipped), and the Q5 target digest if approved.
- `HtmlAllowList` (BR-6), `FormulaGuard` (BR-8).
- Unit tests: a full truth table for the merge rules. Target ≥ 90% coverage in Core.

### Phase 2 · Client, auth and discovery (2 d)
- `login --url` stores the key with `Devlooped.CredentialManager` (Windows, macOS keychain, libsecret). `VC_URL` and `VC_API_KEY` take precedence. The key is redacted in every log.
- `VcApiClient` with the retry policy and bounded parallelism (default 4).
- `catalogs`: prints id, code, default language and other languages.
- `categories --catalog`: prints the tree with id, code and path.

### Phase 3 · Export (4 d)
- Selection resolver: catalog, `--category` (id, code or path), `--include-subcategories`, `--include-variations`, `--sku`/`--sku-file` (unknown SKUs become warnings, AC3), `--exclude-category` (outline filter).
- Loader: page through listentries (200 per page), call plenty in chunks, build `TranslationUnit`s with owned values only.
- Row builder: field groups, languages (default: all non-default languages), `--status missing` (AC4), source digest.
- XLSX writer: frozen header, filters, grey locked read-only columns, sheet protection without a password, every cell as text, wrapped HTML cells, hidden digest column. Instructions and Export Info sheets. A 32,767-character overflow → error suggesting CSV.
- CSV writer and `--split-by-language`.
- Tests: compare the output's structure with the attached demo export.
- **AC:** 1, 2, 3, 4.

### Phase 4 · Import (5 d)
- Reader: XLSX or CSV. Validate the header (missing columns, renamed or reordered headers) and Export Info (catalog id must match, warn after 30 days).
- Pre-flight: permission probe. Without `catalog:update`, exit 1 before anything is written (AC9).
- Plan: group rows by product, read the products fresh, and run `MergeEngine`.
- `--dry-run`: write only `file.results.xlsx` (AC5).
- Apply: `ProductPatchBuilder` → batch PATCH (about 20 per batch) → per-product fallback on failure. Products where every action is Unchanged are not patched (AC8, BR-7).
- Results workbook: `Action: <lang>` and `Message: <lang>` columns plus a Summary sheet. Exit codes 0, 2 and 1.
- **AC:** 5, 6, 7, 8, 9.

### Phase 5 · Robustness and UX (2 d)
- Checkpoint file `<file>.checkpoint.json` (file SHA-256 plus finished product ids). `import --resume`.
- Progress bar with ETA (Spectre.Console), `--verbose` log file, and a log line for each `--accept-stale` override.

### Phase 6 · Packaging and docs (1.5 d)
- `dotnet tool install -g VirtoCommerce.Translate`, a Docker image, a README with the end-to-end flow, and an Instructions sheet text reviewed by product.

### Phase 7 · End-to-end verification (1.5 d)
- Re-run the demo scenario (B2B Demo Catalog, `06f59`, en-US → de-DE). It should match the attached results: 23 Applied, 3 Unchanged, 1 Deleted.
- Import the same file again → everything Unchanged (AC8).
- Edit a source text after export → Stale (AC7).
- Generate 10k products and time the export (AC10).
- Storefront check: xAPI `product(cultureName: "de-DE")` shows the new name and description after indexing (AC11). Requires `Catalog.Search.EventBasedIndexation.Enable = true` (the default), which goes in the README as a prerequisite.

**Total ≈ 21 developer-days (about 4 weeks).** The design artifact estimated 1–3 weeks for this option.
If the 3-week budget is fixed, here is an MVP cut (≈ 15 d) to propose:
1. Defer `--split-by-language` and the CSV format.
2. Defer checkpoint resume.
3. Defer the Docker image.

Stretch goals, not in either estimate: XLIFF 2.1 (+3 d), `--mt` pre-fill hook (+2 d).

---

## 5. Acceptance criteria traceability

| AC | Covered by | Test |
|---|---|---|
| 1 | Phase 3 writer | Files.Tests + E2E |
| 2 | Selection resolver (S2) | Client.Tests + E2E |
| 3 | SKU resolver warnings | Client.Tests |
| 4 | `--status missing` | Core.Tests |
| 5 | Dry run | E2E (catalog unchanged: compare product `modifiedDate`) |
| 6 | BR-2 | Core.Tests truth table + E2E |
| 7 | BR-3 | Core.Tests + E2E |
| 8 | BR-7, skip unchanged patches | E2E (no `modifiedDate` change on second run) |
| 9 | Permission probe | E2E with a read-only API key |
| 10 | Paging and parallelism | Perf run with a generated catalog |
| 11 | Event indexing | Manual xAPI check |

---

## 6. Risks

| Risk | Mitigation |
|---|---|
| Client-side merge overwrites an edit made between read and write | Re-read just before writing, small batches, every change listed in the results file. Q5 target digest. Long term: server-side Merge API. |
| JSON Patch by array index (`reviews/{i}`, `properties/{i}`) points at the wrong element if the product changes in the meantime | Build indexes from the fresh read made just before the write, in the same batch. Verify the result by re-reading in E2E. |
| A product exists in the database but isn't indexed | The database-backed listentries search is used, never the indexed one (F3). |
| Products sharing one code across catalogs | Resolve codes only within `--catalog`. Prefer `Product Id` when it's present. |
| Excel auto-formatting (dates, leading zeros) | Every cell is typed as text. Round-trip tests. |
| Separate bug: Generic Export `ExportableProduct.FromModel` drops `LocalizedName` | Out of scope. File it as its own bug. |

---

## 7. Definition of done
- All ACs pass, in E2E where marked.
- Core coverage ≥ 90%.
- CI is green on Windows, macOS and Linux.
- The demo scenario reproduces the attached results.
- The README and Instructions sheet are reviewed.
- The tool is published as a pre-release on NuGet.
- Follow-up tickets are filed: the `LocalizedName` export bug, the F1 property PATCH data loss in `vc-module-catalog`, and the server-side Merge API.

---

## 8. Re-estimate: Claude Code as the main development tool

Assumes Claude Code writes the code, tests and docs. The developer makes decisions, reviews every diff, and does the checks that need eyes on Excel or a storefront. Needs a local VC instance (B2B Demo Catalog) that Claude Code can call, and `dotnet` plus `gh` on the machine.

| Phase | Manual (d) | With Claude Code (d) | What speeds up | What doesn't |
|---|---|---|---|---|
| 0 Spikes + repo | 2 | 1 | Scripted API probes (curl/xUnit), repo and CI skeleton | Waiting on the local instance; deciding on the findings |
| 1 Core library | 3 | 1 | Pure logic plus truth-table tests: the best fit | Reviewing the merge truth table line by line |
| 2 Client, auth, discovery | 2 | 0.75 | Typed client, Polly, WireMock tests | Credential store on macOS/Linux (CI matrix only, or a manual run) |
| 3 Export | 4 | 1.5 | Selection, row builder, ClosedXML writer | Opening the workbook in Excel to check locking, colours, text cells |
| 4 Import | 5 | 2 | Reader, plan, patch builder, results workbook | Careful review: this phase writes to the catalog. Dry-run before every real run |
| 5 Robustness/UX | 2 | 0.5 | Checkpoint, progress, logging | — |
| 6 Packaging/docs | 1.5 | 0.5 | Tool packaging, Dockerfile, README | Product review of the Instructions text |
| 7 E2E verification | 1.5 | 1 | Scripted demo re-run and 10k-product data generator | Wall-clock time of the perf run, indexing, the manual xAPI check |
| **Total** | **21** | **≈ 8.25** | | |

- **Realistic range: 8–10 working days (about 2 weeks)**, with buffer for review rounds and surprises from the Phase 0 spikes.
- **MVP cut (same deferrals as §4): about 6–7 days.**
- **Biggest swing factor:** Phase 0. If S1 shows JSON Patch can't address `localizedName` or reviews cleanly, the write path needs a workaround (+1–2 days either way).
- **Where your time goes:** about 40% review, 30% decisions and refinement, 30% hands-on checks (Excel, storefront, perf).

---

## 9. Phase 0 results (2026-11-09)

Details: [spikes/FINDINGS.md](../spikes/FINDINGS.md). Environment: `env/setup-local-platform.ps1` (platform 3.1096.0, Catalog 3.1051.0, PostgreSQL).

| Finding | Status after the spikes |
| --- | --- |
| F1 · language PATCH deletes other languages | **Confirmed.** en-US source value removed. File a bug |
| F2 · bulk PATCH all-or-nothing | **Confirmed.** One unknown id → 404, nothing saved |
| F3 · use database-backed `listentries` | **Confirmed.** Direct, sub-categories and variations behave as AC2 requires. Paging stable with `sort=id` |
| F4 · JSON Patch path for names | **Resolved:** `/localizedName/values/{lang}`. Wire shape is `{"values":{…}}`; a flat dictionary is silently ignored |
| F5 · inherited values on variations | **Resolved:** use `isInherited` on each review and each property value. The property-level flag is always true for catalog-level properties |
| **F8 (new)** · saving a product that has variations → 500 duplicate `PK_Item` | **Blocker, with a verified workaround:** add `replace /variations null` to every patch document. File a bug. Check whether SQL Server is affected too |
| F9 (new) · UTF-8 | The client must decode and send UTF-8 explicitly. Add an ä ö ü ß round-trip test |
| SKU lookup | `products-by-codes` silently drops unknown codes, so the tool diffs them itself (AC3) |
| Permission probe | Admins return an empty `permissions` list with `isAdministrator=true`. Anonymous `currentuser` also returns 200 |

Phase 0 took about 0.5 day of the 1 day estimated with Claude Code. The F8 workaround means no plan change for Phases 1–4.

---

## 10. Phase 7 results (2026-11-16)

End-to-end tests: `tests/VirtoCommerce.CatalogTranslation.E2E.Tests` (see the README, "End-to-end tests"). They run the CLI in-process against the local platform (3.1096.0 on PostgreSQL, Lucene search) and the seeded catalog `vcst6666-test`.

| AC | Result | How it was checked |
| --- | --- | --- |
| 5 · dry run | **Pass** | The results workbook shows Applied; product `modifiedDate` and values are unchanged |
| 6 · merge, `[DELETE]` | **Pass** | Name, property value and a variation's own name are written; the variation stays linked (F8). `[DELETE]` removes only de-DE; en-US stays (F1) |
| 7 · stale | **Pass** | After the en-US source is edited through the API, the row is Stale (exit 2). `--accept-stale` → Applied, with a note |
| 8 · second run changes nothing | **Pass** after two fixes (below) | Same file again → `Saved 0 product(s)`, `modifiedDate` unchanged. Also checked for list properties, 3 rounds |
| 9 · read-only key | **Pass** | A user with only `catalog:access` and `catalog:read`: export works, import stops with "lacks catalog:update; nothing was written", the dry run works |
| 10 · 10k products | **Pass** | Export of 10,000 products × 3 target languages (60,000 rows) takes **21 s**; the target is 10 min |
| 11 · storefront | **Pass** | xAPI `product(cultureName: "de-DE")` returns the imported name and description on the first poll after import (event-based indexing). en-US is unchanged |

The full 10k run (dev laptop, platform and PostgreSQL on the same machine):

| Step | Time |
| --- | --- |
| generate catalog (test only) | 62 s |
| export | 21 s |
| import `--dry-run` | 24 s |
| import (10,000 products saved) | 365 s |
| re-import (all Unchanged, 0 saved) | 113 s |

### Bugs found and fixed in Phase 7
1. **`[DELETE]` on several values of one list property removed only the first.** For example, `Features[1]` and `Features[2]` in one file. Positions were recomputed after each delete, so `[2]` pointed past the end, yet the results said Deleted. Fixed in `ProductPatchBuilder`; there is a unit test.
2. **List values created in one save came back in random order (F10),** so a re-import "fixed" them again. In the 10k run, 4,903 products were saved a second time. New values now get client-made ids that sort in file order. Before the fix, 4 of 10 live rounds were swapped; after it, 0 of 10, and 0 of 10,000 products in the 10k re-import.

### Not done
- **Demo scenario** (B2B Demo Catalog `06f59`, expected 23 Applied, 3 Unchanged, 1 Deleted): the local platform has no B2B demo catalog, and the attached demo workbook isn't available here. It needs a platform with the demo data.
- **CI on Windows, macOS and Linux, and the Docker image build:** the branch isn't pushed yet.
- **Environment note:** under bursts of saves, the local platform sometimes timed out connecting to PostgreSQL on Windows and recovered within a minute. The perf generator now saves 2 batches at a time.
