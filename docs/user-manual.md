# vc-translate user manual

`vc-translate` moves the texts of a Virto Commerce catalog to Excel and back. You use it to translate product names, descriptions and multilanguage properties into other languages without editing products one by one in the back office.

The work goes in four steps:

| Step | Who | What happens |
| --- | --- | --- |
| [1. Set up](#1-set-up) | Administrator and catalog manager, once | The catalog gets its languages, the manager gets an API key and installs the tool |
| [2. Export](#2-export) | Catalog manager | The tool writes a workbook with the texts to translate |
| [3. Translate](#3-translate) | Translator | The translator fills in one column per language in Excel |
| [4. Import](#4-import) | Catalog manager | The tool checks the workbook, shows what would change, then saves the translations |

Translators need only Excel. They don't install the tool and don't need access to the platform.

For every option of every command, see the [command reference](../README.md#command-reference) in the README.

---

## 1. Set up

### 1.1 Prepare the catalog (administrator)

In the back office, open **Catalog**, select the catalog and check **Languages**:

- The **default language** is the source language. The tool reads it and never changes it.
- Every **language you want to translate into** must be in the list. Add the missing ones before you export. The tool exports and imports only languages of the catalog.

Imported texts reach the storefront through the search index. Check that **Settings > Catalog > Search > Catalog.Search.EventBasedIndexation.Enable** is on (it is by default). Each saved product is then re-indexed within seconds. If it is off, run indexing after every import.

### 1.2 Create an API key (administrator)

The tool signs in with an API key, not with a user name and password. The key acts with the permissions of the user it belongs to.

1. In the back office, open **Security > Users** and select the user the catalog manager works as. A dedicated user such as `translation-bot` is a good idea: you can see its changes and revoke its key on its own.
2. Give the user a role with these permissions:

   | Task | Permissions |
   | --- | --- |
   | Export and dry-run imports | `catalog:read` |
   | Import | `catalog:read` and `catalog:update` |

   Administrators have every permission.
3. Open **API keys** on the user and create a key.
4. Hand the key to the catalog manager over a safe channel, for example a password manager. Don't send it by e-mail or chat.

To stop access later, delete or disable the key on the same page.

### 1.3 Install the tool (catalog manager)

You need the [.NET 8 runtime](https://dotnet.microsoft.com/download) or later. Check with `dotnet --list-runtimes`.

Install the tool:

```powershell
dotnet tool install -g VirtoCommerce.Translate
```

Until the package is published on a NuGet feed, install it from a `.nupkg` file. Download the `nupkg` artifact of a CI run of the [vc-translate repository](https://github.com/VirtoCommerce/vc-translate/actions), unpack it to a folder, and run:

```powershell
dotnet tool install -g VirtoCommerce.Translate --add-source C:\path\to\folder-with-nupkg
```

Check that it works:

```powershell
vc-translate --version
```

To update later, run `dotnet tool update -g VirtoCommerce.Translate` (with the same `--add-source` if you install from a file).

If you can't install .NET, the tool also runs in Docker; see [Install](../README.md#install) in the README.

### 1.4 Sign in (catalog manager)

Run `login` once with the address of the back office:

```powershell
vc-translate login --url https://admin.example.com
```

The tool asks for the API key. Paste it and press Enter; the key isn't shown while you type. The tool then:

- checks that the key works and which permissions it has;
- saves the key in the operating system's credential store (Windows Credential Manager, the macOS Keychain or the Linux keyring);
- remembers the URL, so later commands don't need `--url`.

```text
Signed in to https://admin.example.com/ as translation-bot. The key is saved in the OS credential store.
```

The key is never written to workbooks, logs or messages.

**Several platforms** (for example staging and production): run `login` for each URL. Commands use the URL of the last `login`; pass `--url` to choose another one.

**Signing out:** `vc-translate logout` removes the saved key.

**Scripts and CI:** instead of `login`, set the environment variables `VC_URL` and `VC_API_KEY`.

---

## 2. Export

### 2.1 Find the catalog and categories

List the catalogs and their languages:

```powershell
vc-translate catalogs
```

List the categories of a catalog, with their paths, codes and ids:

```powershell
vc-translate categories --catalog "B2B Demo Catalog"
```

You can name a catalog by its name or id, and a category by its id, code or path (`Car, SUV and Van/Tires`).

### 2.2 Choose what to export

Export the whole catalog:

```powershell
vc-translate export --catalog "B2B Demo Catalog"
```

Usually you export a part of it. Combine these options:

| You want | Add |
| --- | --- |
| The products of a category | `--category "Car, SUV and Van"` (repeat for more categories) |
| Also the products of its sub-categories | `--include-subcategories` |
| Also the variations of each product | `--include-variations` |
| Specific products | `--sku ABC-123` (repeatable) or `--sku-file codes.txt` (one code per line) |
| Leave some categories out | `--exclude-category "Car, SUV and Van/Clearance"` |
| Only some languages | `--languages de-DE,fr-FR` (default: every language except the default one) |
| Only some kinds of text | `--fields name,description,properties` (default: all three) |
| Only what still needs translating | `--status missing` |
| One workbook per language, one per translator | `--split-by-language` |
| A different file name or folder | `-o translations\tires.xlsx` |

Example:

```powershell
vc-translate export --catalog "B2B Demo Catalog" --category "Car, SUV and Van" --include-subcategories --include-variations --languages de-DE,fr-FR
```

```text
Selected 87 products (12 variations) from B2B Demo Catalog.
Wrote 412 rows (de-DE, fr-FR) to B2B-Demo-Catalog_06f59_20261116-0946.xlsx
```

If a SKU from `--sku` or `--sku-file` doesn't exist, the tool lists it as a warning and exports the rest.

**What gets exported:**

- the product **name**;
- each **description** (full review, quick review and so on), one row per description type;
- each **multilanguage property** that isn't a dictionary property. A property with several values gets one row per value: `property:Features[1]`, `property:Features[2]`…

Values a variation inherits from its main product aren't exported for the variation. They are translated once, on the main product.

### 2.3 Send the workbook

Send the `.xlsx` file to the translators, together with [section 3](#3-translate) of this manual. Return it soon: if someone edits a source text in the back office while the file is being translated, that row is rejected on import (see [Stale](#stale-rows)).

Keep the file name. Import uses the file to find the catalog and products.

---

## 3. Translate

This section is for translators.

### 3.1 The workbook

The workbook has three sheets:

- **Translations:** the texts. You work here.
- **Instructions:** a short version of these rules.
- **Export Info:** where the texts came from. Don't change it.

On the Translations sheet, each row is one text of one product.

| Column | Contains |
| --- | --- |
| Product Code, Product Id, Product Name, Category Path | Which product the text belongs to |
| Field | Which text it is: `name`, `description:FullReview`, `property:Material`, `property:Features[2]`… |
| Field Type | `Text` or `Html` |
| Source Language, Source Value | The text to translate |
| **Translation: de-DE**, **Translation: fr-FR**… | **Your translations, one column per language** |
| Status: de-DE… | `Missing` or `Translated` when the file was exported. It doesn't update while you type |

The grey columns are locked. You type only in the white **Translation** columns.

### 3.2 The rules

| In a Translation cell | What happens on import |
| --- | --- |
| You type a text | It's saved as the translation |
| You leave the cell empty | The current translation stays as it is |
| You type `[DELETE]` | The current translation is removed; the other languages aren't touched |

A cell that already has text holds the current translation from the catalog. Change it only if it needs fixing. If you leave it as it is, nothing is saved for it.

**Descriptions in HTML** (Field Type `Html`): translate the text between the tags and keep the tags as they are.

```html
<p>Durable <strong>all-season</strong> tire.</p>
<p>Robuster <strong>Ganzjahres</strong>reifen.</p>
```

Formatting tags such as `p`, `br`, `strong`, `em`, `ul`, `ol`, `li`, `a`, `h1`–`h6`, `table` and `img` are fine. Scripts, `iframe`, `style` blocks and event attributes such as `onclick` are rejected.

**Lists** (`property:Features[1]`, `[2]`, `[3]`…): translate every value of the list, in order. Each language must have as many values as it has rows filled from the top: you can't fill `[3]` while `[2]` stays empty. To remove values, delete from the last one up.

**Text that looks like a formula:** a translation starting with `=`, `+`, `-` or `@` stays text. Excel shows an apostrophe in front of it in the formula bar; it isn't part of the text.

### 3.3 What not to do

- Don't rename, move, add or delete columns or sheets.
- Don't change the grey columns.
- Don't copy rows to other files and back. Filtering and sorting rows is fine.
- Save the file as `.xlsx` with the same name.

### 3.4 CSV files

If you received a `.csv` file instead of a workbook, keep the same rules. When you save it in Excel, choose **CSV UTF-8 (Comma delimited)**, not plain **CSV (Comma delimited)**, or letters such as ä, é and ß are lost.

---

## 4. Import

This section is for the catalog manager.

### 4.1 Dry run first

A dry run checks the workbook against the catalog as it is now and changes nothing:

```powershell
vc-translate import B2B-Demo-Catalog_06f59_20261116-0946.xlsx --dry-run
```

```text
  de-DE: 23 Applied, 3 Unchanged, 1 Deleted, 1 Error
Dry run: 9 product(s) would be saved; nothing was written.
```

It writes a results workbook next to the file: `B2B-Demo-Catalog_06f59_20261116-0946.xlsx.results.xlsx`. It has:

- a **Results** sheet: every row of the file, with an **Action** and a **Message** column per language;
- a **Summary** sheet: the counts per action and language.

Filter the Action columns for **Error** and **Stale** and read the messages.

### 4.2 What the actions mean

| Action | Meaning | What to do |
| --- | --- | --- |
| Applied | The translation will be saved (or was saved) | Nothing |
| Deleted | `[DELETE]` removes the translation | Nothing |
| Unchanged | The cell is empty, equals the current translation, or there's nothing to delete | Nothing |
| Skipped | The text can't be saved here: the field isn't translatable, or the variation inherits it from its main product | Translate it on the main product |
| Stale | The text changed in the catalog after the export | See [Stale rows](#stale-rows) |
| Error | The row can't be saved; the message says why | Fix the row, then run the dry run again |

Common errors and their fixes:

| Message says | Fix |
| --- | --- |
| Unknown product or field | The product was deleted or the cell was moved. Check the row against the catalog |
| Duplicate row | The same product and field appear twice. Keep one |
| Language not in the catalog | Add the language to the catalog (section 1.1), or remove the column's translations |
| HTML not allowed | Remove the tag or attribute the message names |
| A list value would leave a gap or move later values | Fill the earlier values of the list too, or delete from the last value up |

### <a id="stale-rows"></a>4.3 Stale rows

A row is Stale when, after the export:

- someone changed the **source text** in the back office, so the translation may no longer match it; or
- someone changed the **translation** in the back office, and the workbook would overwrite that edit.

Stale rows aren't saved. You can:

- **Re-export** the products, copy the translations over and send the new rows back to the translator; or
- **review** the rows in the results workbook and, if the translations are still right, import with `--accept-stale`. Each override is listed in the output.

### 4.4 Import

When the dry run looks right, run the same command without `--dry-run`:

```powershell
vc-translate import B2B-Demo-Catalog_06f59_20261116-0946.xlsx
```

```text
  de-DE: 23 Applied, 3 Unchanged, 1 Deleted, 1 Error
Saved 9 product(s).
```

The results workbook is written again, now with what was actually saved.

What you can rely on:

- Only the languages and texts in the file are changed. The source language and the other languages stay as they are.
- Rows with an Error or Stale action are left out; the other rows of the same product are saved.
- If someone edits a product in the back office during the import, that product is reported as an Error instead of being overwritten.
- Importing the same file again saves nothing. After you fix some rows, you can import the whole file again.

The command ends with exit code `0` when every row was saved, unchanged or skipped, `2` when some rows are Error or Stale, and `1` when the command itself failed.

### 4.5 If the import stops

If the import is interrupted (network failure, Ctrl+C, a closed laptop), run the same command with `--resume`:

```powershell
vc-translate import B2B-Demo-Catalog_06f59_20261116-0946.xlsx --resume
```

Products already saved are skipped. The progress is kept in `<file>.checkpoint.json` next to the workbook and deleted when the import finishes. Don't edit the workbook in between: an edited file can't resume. To start over instead, delete the checkpoint file.

If a row reports **Probably saved** or **Maybe not saved**, the platform didn't answer in time. Run the import again: rows that were saved come out Unchanged.

### 4.6 Check the storefront

Open a product on the storefront in the translated language. With event-based indexing on, the new texts show within a minute. Otherwise run indexing in the back office first.

---

## Troubleshooting

| Message | Cause and fix |
| --- | --- |
| `No platform URL` / `No API key` | Run `vc-translate login --url <back office address>` |
| `The API key was not accepted` | The key is wrong or was revoked. Ask the administrator for a new one and run `login` again |
| `lacks the catalog:update permission; nothing was written` | The key's user may only read. Ask the administrator for `catalog:update` (section 1.2) |
| `The OS credential store isn't available` | Linux without a keyring: set `VC_URL` and `VC_API_KEY` instead |
| `... uses plain http; the API key is sent unencrypted` | Use the `https://` address of the back office |
| `... already exists. Use --force` | Choose another name with `-o`, or add `--force` to overwrite |
| `... characters don't fit in an Excel cell` | A text is longer than Excel allows. Export with `--format csv` |
| `The file was exported from catalog X, not Y` | Import into the catalog the file came from |
| `... is left from an interrupted import` | Add `--resume`, or delete the checkpoint file to start over |
| `... isn't UTF-8 text` | The CSV was saved as plain "CSV (Comma delimited)". Save it again as "CSV UTF-8 (Comma delimited)" |
| Many Stale rows | The catalog changed after the export. See [Stale rows](#stale-rows) |

For anything else, run the command again with `--verbose`. The tool writes a `.log` file next to the workbook with every request and every row decision; send it to support. The log never contains the API key.
