# vc-translate feature demo (VCST-6666)

This is a 15-minute demo of the translation round trip on a local platform. A catalog manager exports a catalog, a translator fills the workbook, and the manager checks it with a dry run and imports it. The result shows up on the storefront. The demo also shows what the tool refuses to do.

Every command and output below comes from a rehearsal on 2026-11-16. The setup script resets the catalog, so the numbers come out the same every time.

## What's in this folder

| File | What it is |
| --- | --- |
| `Setup-Demo.ps1` | Starts the local platform, re-creates the demo catalog, prepares the storefront and copies the workbooks to `work\`. Run it before every demo |
| `Connect-Demo.ps1` | Dot-source it (`. .\demo\Connect-Demo.ps1`) so `vc-translate` uses the local platform in your PowerShell window |
| `Show-Storefront.ps1` | Shows a product the way the storefront API returns it, for one language |
| `Edit-Source.ps1` | Changes an English text after the export, like an editor would in the back office (`-Undo` restores it) |
| `files\1-export.xlsx` | What `vc-translate export` produces for the demo catalog |
| `files\2-translated.xlsx` | The same workbook after the translator filled it, with one deliberate mistake |
| `files\3-translated-fixed.xlsx` | The translator's corrected file |
| `vc-translate-showcase.mp4` | A 1:44 silent video of steps 1-8, recorded live; for when you can't run the demo |
| `video\` | The scripts that recorded and rendered the video |

The demo catalog is **VCST-6666 Translation Test**. Its source language is en-US, and it has de-DE and fr-FR as target languages.

| Product | What it shows |
| --- | --- |
| SKU-1042 Cordless drill 18V | A German name and description already exist. Material has en+de values; Features has two English values. Voltage is not translatable |
| SKU-1042-B | A variation of SKU-1042 with its own name; everything else is inherited from the main product |
| SKU-1043 Hammer drill 750W | English only, with an HTML description |
| SKU-2001 Impact driver | English only, with a Material value |
| SKU-3001 Garden hose 25m | Already has a French name |

The translator's changes in `2-translated.xlsx`:

| Product | Field | Language | Typed | Shows |
| --- | --- | --- | --- | --- |
| SKU-1042 | name | fr-FR | Perceuse sans fil 18V | a new translation |
| SKU-1042 | description:QuickReview | de-DE | Kompakter 18-V-Bohrer für jeden Tag. | a new translation |
| SKU-1042 | property:Material | de-DE | `[DELETE]` | removing one language only; English stays |
| SKU-1042 | property:Features[1], [2] | de-DE | Bürstenloser Motor, LED-Arbeitslicht | a list property, value by value |
| SKU-1042-B | name | de-DE | Akku-Bohrschrauber 18V, blau | a variation's own text |
| SKU-1043 | name | de-DE | Schlagbohrmaschine 750W | a new translation |
| SKU-1043 | description:FullReview | de-DE | `<p onclick="track()">…</p>` | **the mistake:** HTML that isn't allowed |
| SKU-2001 | name | fr-FR | Visseuse à chocs | a new translation |
| SKU-2001 | property:Material | fr-FR | `=Boîtier aluminium` | text starting with `=` stays text, not a formula |

Every other translation cell is empty, so it keeps whatever the catalog has.

## One-time preparation

1. **Local platform.** If you don't have it yet, run the following. It takes about 15 minutes and installs nothing system-wide.

   ```powershell
   .\env\setup-local-platform.ps1 -PgBin 'D:\PostgreSQL\bin'
   ```

   You get:
   - its own PostgreSQL cluster on port 5433;
   - the platform on http://localhost:10646;
   - an admin API key in the git-ignored `spikes\.vc-local.env`.

2. **The tool.** Install it from this repository:

   ```powershell
   dotnet pack src\vc-translate\vc-translate.csproj -c Release -o artifacts
   dotnet tool install -g VirtoCommerce.Translate --add-source .\artifacts
   ```

   After a code change, run `dotnet tool update -g VirtoCommerce.Translate --add-source .\artifacts`. Without installing, you can also run `dotnet run --project src\vc-translate -- <command>`.

3. **Before the audience arrives,** from the repository folder:

   ```powershell
   .\demo\Setup-Demo.ps1        # starts the platform if needed, resets the catalog (1-5 minutes)
   . .\demo\Connect-Demo.ps1    # note the leading dot
   cd demo\work
   ```

   - **Back office:** open http://localhost:10646 in a browser and sign in as `admin`. On a fresh install the initial password is `store`, and the platform asks you to change it. If the page says "No admin UI is installed on this instance", the back office module is missing; see Troubleshooting.
   - **Excel:** open `1-export.xlsx` and `2-translated.xlsx`.
   - **If you open `results.xlsx` files in Excel:** close them before running an import. Excel locks the files it has open.

## The demo

### 1. The catalog and its languages (1 min)

```powershell
vc-translate catalogs
```
```text
Id             Name                        Default  Other languages  Virtual
vcst6666-test  VCST-6666 Translation Test  en-US    de-DE, fr-FR
```

```powershell
vc-translate categories --catalog "VCST-6666 Translation Test"
```
```text
Path                          Code         Id
Garden                        garden       vcst6666-garden
Tools                         tools        vcst6666-tools
  Tools/Power tools           power-tools  vcst6666-power-tools
    Tools/Power tools/Drills  drills       vcst6666-drills
```

You'll also see `vcst6666-perf` if the 10k performance test ran on this platform.

> **Say:** "The tool works on the catalog's own languages. The default language is the source and is never overwritten."

### 2. Export (2 min)

```powershell
vc-translate export --catalog "VCST-6666 Translation Test" --include-variations -o my-export.xlsx
```
```text
Selected 5 products (1 variation) from VCST-6666 Translation Test.
Wrote 12 rows (de-DE, fr-FR) to ...\demo\work\my-export.xlsx
Done in 1.7 s.
```

Open `my-export.xlsx` (or `1-export.xlsx`, which is the same) in Excel. **Show:**
- **The Translations sheet** has one row per product and text. The grey columns (code, name, category, field, source) are locked. The white `Translation: de-DE` and `Translation: fr-FR` columns are where the translator types. Existing translations are already filled in, for example SKU-1042's German name and SKU-3001's French name.
- **The Status columns** say Missing or Translated, and you can filter by them. `--status missing` exports only what still needs work.
- **The Instructions sheet** holds the rules for the translator, in their language rather than the tool's.
- **The Export Info sheet** records the catalog, URL, languages and time. Import checks the file against it.
- **Selection options:** `--category "Tools/Power tools" --include-subcategories`, `--sku`, `--languages de-DE`, `--fields name,description`, `--split-by-language`, `--format csv`.

### 3. The translator's work (1 min)

Open `2-translated.xlsx` and point at the table above: new texts, a `[DELETE]`, a list property, a variation, a text starting with `=`, and the `onclick` mistake.

### 4. Dry run: what would happen (3 min)

```powershell
vc-translate import 2-translated.xlsx --dry-run
```
```text
Dry run 12 rows (de-DE, fr-FR) into VCST-6666 Translation Test (vcst6666-test).
  de-DE: 5 Applied, 5 Unchanged, 1 Deleted, 1 Error
  fr-FR: 3 Applied, 9 Unchanged
Dry run: 4 product(s) would be saved; nothing was written.
Results: ...\demo\work\2-translated.results.xlsx (2.9 s)
```

Open `2-translated.results.xlsx`. **Show:**
- **The Results sheet** has every row with `Action` and `Message` per language. The non-Unchanged German rows:

  | Product | Field | Action: de-DE | Message |
  | --- | --- | --- | --- |
  | SKU-1042 | description:QuickReview | Applied | |
  | SKU-1042 | property:Features[1] | Applied | |
  | SKU-1042 | property:Features[2] | Applied | |
  | SKU-1042 | property:Material | Deleted | |
  | SKU-1042-B | name | Applied | |
  | SKU-1043 | name | Applied | |
  | SKU-1043 | description:FullReview | **Error** | HTML not allowed: onclick attribute on &lt;p&gt; |

- **The Summary sheet** has counts per language and says "Dry run: nothing was written".
- **The back office:** SKU-1043 still has no German name. Nothing was written.

> **Say:** "Empty cells keep the current text. Unsafe HTML is rejected per row; the rest of the file still goes in. Exit code 2 tells a script that some rows were rejected."

### 5. Import (1 min)

```powershell
vc-translate import 2-translated.xlsx
```
```text
Importing 12 rows (de-DE, fr-FR) into VCST-6666 Translation Test (vcst6666-test).
  de-DE: 5 Applied, 5 Unchanged, 1 Deleted, 1 Error
  fr-FR: 3 Applied, 9 Unchanged
Saved 4 product(s).
```

**Show in the back office:**
- **SKU-1043:** it now has a German name.
- **SKU-1042:** Material has lost its German value, and the English value is still there.
- **SKU-1042-B:** the variation has its German name and is still a variation of SKU-1042.
- **SKU-2001:** the French Material is `=Boîtier aluminium`, stored as text.

### 6. The storefront (1 min)

```powershell
..\Show-Storefront.ps1 -Sku SKU-1043 -Culture de-DE
```
```text
SKU-1043 in de-DE (storefront)
  name: Schlagbohrmaschine 750W
```

The product is re-indexed on save, so the storefront API shows the German name within seconds. The German description is missing because that row was rejected.

### 7. Fix and import again; a second run changes nothing (2 min)

The translator removed `onclick` in `3-translated-fixed.xlsx`:

```powershell
vc-translate import 3-translated-fixed.xlsx
```
```text
  de-DE: 1 Applied, 11 Unchanged
  fr-FR: 12 Unchanged
Saved 1 product(s).
```

```powershell
..\Show-Storefront.ps1 -Sku SKU-1043 -Culture de-DE
```
```text
SKU-1043 in de-DE (storefront)
  name: Schlagbohrmaschine 750W
  FullReview [de-DE]: <p>750-W-Motor mit Schlagfunktion für Mauerwerk.</p>
```

```powershell
vc-translate import 3-translated-fixed.xlsx
```
```text
  de-DE: 12 Unchanged
  fr-FR: 12 Unchanged
Saved 0 product(s).
```

> **Say:** "Re-importing the same file is safe. Nothing is saved twice, so it can't overwrite later edits by accident. Exit code 0: everything is in."

### 8. The English changed while the file was at the translator (3 min)

Reset, then change an English text after the export. Use the back office (open Cordless drill 18V, SKU-1042, and edit its English QuickReview description) or the script:

```powershell
..\Setup-Demo.ps1 -SkipStart
..\Edit-Source.ps1
```
```text
SKU-1042 QuickReview (en-US) is now: Compact 18V drill for everyday jobs. Now with a carrying case.
```

```powershell
vc-translate import 2-translated.xlsx --dry-run
```
```text
  de-DE: 4 Applied, 5 Unchanged, 1 Deleted, 1 Stale, 1 Error
```

In the results workbook, the QuickReview row is **Stale**: "The source text changed after export; check the translation or use --accept-stale." The German was written for the old English text, so it isn't applied silently.

If the translation is still right:

```powershell
vc-translate import 2-translated.xlsx --dry-run --accept-stale
```
```text
note: row 7 SKU-1042 description:QuickReview de-DE: source changed after export; applied because of --accept-stale.
  de-DE: 5 Applied, 5 Unchanged, 1 Deleted, 1 Error
```

Every override is listed on screen and, with `--verbose`, in the log. Run `..\Edit-Source.ps1 -Undo` to restore the English text.

### Optional extras

- **Interrupted import:** the demo catalog imports in about 3 seconds, too fast to interrupt by hand. On a big file, for example the 10k catalog, press Ctrl+C during the import. A plain re-run then refuses to start; `--resume` continues, and the results file still covers the whole file.
- **Detailed log:** `--verbose` writes `<file>.log`, with every request, batch and row decision, and never the API key.
- **A key without write permission:** the end-to-end test AC9 creates a read-only user. With that key, export and dry run work, and import stops with "lacks the catalog:update permission; nothing was written".
- **Scale:** the 10k-product test (`VC_E2E_PERF=1`, see the main README) exports 10,000 products × 3 languages in about 21 seconds, and imports them in about 6 minutes.

## Resetting and troubleshooting

- **Reset:** run `.\demo\Setup-Demo.ps1 -SkipStart` at any point (also from inside `demo\work`). It re-creates the catalog and the work folder.
- **The platform doesn't answer:** run `.\env\start-platform.ps1`. Its log is in `C:\vc-translate-env\platform.log`. If PostgreSQL logs "could not reserve shared memory region" (a Windows issue), run `.\env\stop-platform.ps1 -Database`, then start again.
- **"No admin UI is installed on this instance":** since platform 3.1095 the back office is a module of its own. The setup installs `VirtoCommerce.AdminShell`, the Vue back office. For an environment set up before that, run:

  ```powershell
  .\env\stop-platform.ps1
  .\env\setup-local-platform.ps1 -PgBin 'D:\PostgreSQL\bin' -UpdateModules
  ```

  This takes about 5 minutes, re-installs the default modules, and starts and re-seeds the platform.
- **"No platform URL" or "No API key":** dot-source `Connect-Demo.ps1` again in this window.
- **`... is left from an interrupted import`:** delete `<file>.checkpoint.json`, or add `--resume`.

## Re-generating the workbooks

`files\*.xlsx` match the seeded catalog: their Source Digests and Product Ids depend only on the seed texts. If you change `spikes\seed-test-catalog.ps1`, run `.\demo\Setup-Demo.ps1 -SkipStart` and then:

```powershell
$env:VC_E2E_URL = 'http://localhost:10646'; $env:VC_E2E_API_KEY = '<admin key from spikes\.vc-local.env>'
$env:VC_DEMO_OUT = "$PWD\demo\files"
dotnet test tests\VirtoCommerce.CatalogTranslation.E2E.Tests --filter Write_demo_workbooks
```

The translator's texts are in `tests\VirtoCommerce.CatalogTranslation.E2E.Tests\DemoFilesTests.cs`.

## Re-making the video

`vc-translate-showcase.mp4` is rendered from a live run, so re-make it after a change to the tool's output or the demo files. It needs Python with Pillow and openpyxl, `ffmpeg` on `PATH`, and the Windows fonts Cascadia Code and Segoe UI. With the platform running and `Setup-Demo.ps1` run once:

```powershell
python demo\video\capture.py    # runs the demo commands (about 2 minutes), saves output to demo\video\capture
python demo\video\render.py     # writes demo\vc-translate-showcase.mp4
```

`capture.py` resets the demo catalog before, during and after the run. The scenes, captions and timing are in `render.py`.
