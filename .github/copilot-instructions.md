# Invoice Creator — navigation map

WPF app (.NET 10) that fills the bank's inflow form, creates the invoice and archives both by month.
`CLAUDE.md` holds the same facts in summary form; update both together.

## Repository structure

```
InvoiceCreator.slnx
src/InvoiceCreator.Core/       logic shared by both apps, net10.0, no UI
  BankNotice.cs                reads the bank PDF (PdfPig) into BankNotice; UserException
  Documents.cs                 InvoiceData, validation, PDF filling (PDFsharp), file and folder names, e-mail text
  Archive.cs                   scans folders into Inflow, stores letters, derives the state, builds the tree
  Settings.cs                  Bank, Client (profile) and Settings, JSON load/save, migration
  Mail.cs                      mail records, IMailbox, Gmail query, matching letters to inflows, building the reply (MimeKit)
  Statement.cs                 reads bank statements (EUR and RSD layouts, personal transaction list), accounts and movements from the files on disk
  Zenmoney.cs                  accounts and movements: CSV for zenmoney.ru import, zenmoney.json for a future plugin
  ZenmoneyApi.cs               direct sync with api.zenmoney.ru/v8/diff: account matching, what to send
  Backup.cs                    one-way copies of the document folders to other places
  Online.cs                    NBS exchange rate and letter translation, the only web calls besides Gmail
  DriveSync.cs                 one-way mirror of the Drive folder InvoiceCreator (phone); deletes only after a full download
  L.cs                         window language: list of languages, translation
  Languages/*.resx             one file per language, the key is the Russian text
src/InvoiceCreator/            WPF app, net10.0-windows10.0.19041.0
  App.xaml.cs                  loads Settings, opens MainWindow
  MainWindow.xaml(.cs)         all views, styles and theme colours; code-behind, no MVVM
  Signatures.cs                signature library: list, import of a scan (removes paper, crops)
  BalanceChart.cs              balance by day as a drawn element, shows day and sum under the mouse
  ZenmoneyView.xaml(.cs)       the Zenmoney tab inside Accounts: account matching, send; CSV fallback. The token is set in settings
  PdfPages.cs                  PDF pages as images through Windows.Data.Pdf
  GmailBox.cs                  IMailbox over the Gmail API, encrypted key store
  MainWindow.Mail.cs           mail check, drafts, sending, mail settings
  TExtension.cs                XAML markup extension local:T
src/InvoiceCreator.Android/    phone app, net10.0-android, native views built in code; read-only so far (plan in `.github/plans/`)
  MainActivity.cs              Google sign-in, sync, navigation
  Screens.cs, Ui.cs            screens and their building blocks, from `design/concepts/4-zenmoney.html`
tests/InvoiceCreator.Tests/    xUnit: DocumentsTests and MailTests (logic), WindowTests (whole UI flow, screenshots), LanguageTests
design/                        BRIEF.md, concepts/ (chosen: 1-flow), make_icon.py -> app.ico; work/ is Codex scratch
publish/                       release exe
```

### Where to find things

| Need | Place |
|---|---|
| Parsing of the bank letter | `BankNotice.Parse` |
| Coordinates of the filled cells | `Documents.FillNotice` |
| Invoice fields, signature position | `Documents.FillInvoice` |
| Names of files and folders | `Documents.FileNames`, `Documents.FolderName` |
| Checks before creation | `Documents.Validate` |
| E-mail text | `Documents.EmailText` |
| Archive tree, adding documents | `Archive.cs` |
| Refilling an archived inflow | `MainWindow.Refill`, `MainWindow.TargetFolder` |
| Profile fields, settings migration | `Settings.cs` |
| Signature list and import | `Signatures.cs` |
| Gmail sign-in | `GmailBox.cs`, phone `Cloud.cs` |
| Gmail search, reading, sending | `GmailBase.cs`, `Mail.Sync`, `Mail.Send`, `Mail.Keep` |
| Document sync with the phone | `DriveSync.cs`, `Drive.cs` |
| Settings shared with the phone | `Shared.cs`, `MainWindow.SharePhone` |
| Phone screens, creating and sending | `Screens.cs`, `Create.cs`, `Zen.cs` in `InvoiceCreator.Android` |
| Which inflow a letter belongs to | `Mail.Owners`, `Archive.Known` |
| Saving letters, state of an inflow | `Archive.SaveLetter`, `Archive.State` |
| Mail check | `MainWindow.CheckMail`, `MainWindow.Sync` |
| Draft, recipients and headers | `MainWindow.DraftFor`, `Mail.NewReply`, `Mail.Build` |
| PDF preview | `MainWindow.Preview`, `PdfPages.cs` |
| Copies | `Backup.cs` |
| Theme colours | `MainWindow.Colors` |
| Warnings on the review page | `Documents.Warnings` |

### Views

`MainWindow` switches five views with `ShowView`: `ArchiveView` (start page: tree of inflows, one inflow with its letters,
documents and the draft to the bank), `UploadView`, `ReviewView`, `PreviewView`, `SettingsView`. `ShowHome` opens what needs action first,
or `UploadView` when there is nothing to show.

### Dependencies

No DI container: `App` passes `Settings` to `MainWindow`; `Documents` and `Archive` are static.

### Data flow

1. `BankNotice.Read` extracts text lines and parses amount, letter date, payer, commission and, from
   `Po osnovu: INVOICE n DD date`, the invoice number and date.
2. `InvoiceData.From` derives the period: the whole month of the INVOICE date, not of the letter.
3. `Settings.FindClient` picks the profile whose name occurs in the payer line (longest name wins).
4. The user reviews and edits; warnings cover unknown payer, commission and a template of another client.
5. `Documents.Create` validates, builds everything in memory, then writes the files.
6. `Archive.Scan` rebuilds the archive from the folders each time it is opened. There is no database.
7. `MainWindow.Refill` feeds an archived inflow's original letter back into step 1 and replaces its documents in place.
8. `CheckMail` runs on start, on the button, after creation and after saving settings. It saves missing letters into the inflow folders
   and shows a bank letter without a folder as `NewLetter`. `FillLetter` feeds it into step 1; `SendReply` sends the draft.
9. `Backup.Run` copies the document folders to `Settings.BackupFolders`.

## Build commands

```powershell
dotnet test tests/InvoiceCreator.Tests            # needs the owner's real sample PDFs, see below
dotnet publish src/InvoiceCreator -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish
```

- Output: `publish/InvoiceCreator.exe`, one file, needs the .NET 10 Desktop Runtime. Close the running app first.
- `dotnet publish` has no `--no-incremental` switch. `dotnet clean -r win-x64` fails unless a restore for that RID ran last.
- Tests read the bank forms in `<Desktop>/job/srb/invoice/2026-11` and `2026-12` (`*empty.pdf`), the template and
  the contract. They write only to `bin/.../out`, `bin/.../ui`, `bin/.../ui-mail` and temp folders. Elsewhere those tests fail.
- After a UI change look at the screenshots in `tests/InvoiceCreator.Tests/bin/Debug/net10.0-windows10.0.19041.0/ui`, `ui-mail` and `ui-en`.

## Knowledge System (.github/)

| Path | Purpose |
|---|---|
| `.github/copilot-instructions.md` | Navigation map, lookup table, workflow |
| `.github/architecture/conventions.md` | How PDF filling, archive, profiles and UI work |
| `.github/decisions/` | `identity`, `rules`, `style`, `rejected`, `lessons` |
| `.github/plans/` | Plans for multi-session features |
| `.github/retrospectives/` | One file per task |

## Large feature = plan in plans/

Work that spans sessions gets `.github/plans/YYYY-MM-DD-feature.md` with `[ ]` / `[x]` steps.

## End-of-feature checklist

- [ ] All tests pass; changed screens checked in both themes and at 800x600
- [ ] Filled PDFs rendered and looked at if `Documents.cs` changed
- [ ] The owner's folders and `%APPDATA%/InvoiceCreator` are not modified by tests
- [ ] Exe republished and started once
- [ ] `CLAUDE.md` and `.github/` updated, lesson recorded if there is one

## Session retrospective

Append to `.github/retrospectives/<branch>.md`; on `master` or with no task branch, name the file after the task.
Move durable insights to `decisions/lessons.md`.

## Agents & Skills

| Skill (user-scoped, `~/.agents/skills/`) | Use here |
|---|---|
| `orchestration` | Start a Codex worker, e.g. for design work the owner assigns to Codex |
| `impeccable`, `design-taste-frontend` | UI critique and polish |
| `ponytail`, `ponytail-review` | Smallest complete change, review for excess |
| `update-project-docs` | Keep these documents in sync |

No project-scoped agents or skills exist.

## Key Conventions

- User-facing errors are `UserException` with a Russian text. `MainWindow.Try` shows them in the message bar.
- Technical patterns: `architecture/conventions.md`. Code style: `decisions/style.md`.

## Key lessons

- PDFsharp stays pinned at `[6.2.4]`: 6.5+ is AGPL and throws a licence exception.
- The bank form shifts between months. Position text from anchor words, never from fixed Y coordinates.
- A passing test did not prove the signature was drawn. Render the PDF and look at it.
- Store Python redirects `%APPDATA%`. Write app settings with bash or PowerShell, not with Python.
- A XAML style and a brush must not share a resource key.

## Language

Conversation: Russian. UI: Russian and English. Generated documents and e-mail: Serbian. Files under `.github/` and `CLAUDE.md`: English.
