# CLAUDE.md — Invoice Creator

Windows desktop app (WPF, .NET 10) for one entrepreneur in Serbia. It finds the bank's "Obaveštenje o prilivu"
in Gmail, fills it, creates the matching invoice, sends both with the contract to the bank and keeps letters and documents in a month folder.

## Identity and Style

- The owner decides on behaviour and design. Details: `.github/decisions/identity.md`.
- Talk to the owner in Russian. UI texts are Russian with an English version, document and e-mail texts Serbian, these docs English.
- Optimise for correct documents first, then for a flow that is clear when used once a month.

## Principles

- Files on disk are the only source of truth for the archive.
- Never overwrite a file without asking. Build all files in memory before writing any.
- Uncertain bank data is shown for review with a warning, never guessed silently.
- Banks hold the business account (client profiles, linked by `Client.Bank`) and the personal account (a folder of uploaded statements).
- Everything client-specific lives in the client's profile. Mail addresses come only from there, never from
  code or from a received letter. Only the theme and the folders for copies are global.
- Nothing is sent without the owner's confirmation of recipients and attachments.
- Keep personal data (names, IBAN, amounts, signature, sample PDFs) out of the repository and the docs: the GitHub repo is public.
  Real names for tests live in the ignored `tests/InvoiceCreator.Tests/owner.json`; the owner's name and company are settings.

## What NOT to Do

- Do not upgrade PDFsharp or add a second PDF library.
- Do not add a database, MVVM framework or DI container (`.github/decisions/rejected.md`).
- Do not rename output files or restructure month folders: the archive parses these names. The two
  subfolders `From bank` and `To bank` are part of the format; months without them stay flat.
  Folder names are English; `Archive.Migrate` renames the former Russian ones at start.

## Project Knowledge System

| Path | Purpose |
|---|---|
| `.github/copilot-instructions.md` | Navigation map, lookup table, workflow |
| `.github/architecture/conventions.md` | How PDF filling, archive, profiles and UI work |
| `.github/decisions/` | `identity`, `rules`, `style`, `rejected`, `lessons` |
| `.github/plans/` | Plans for multi-session features |
| `.github/retrospectives/` | One file per task |

## Build Commands

```powershell
dotnet test tests/InvoiceCreator.Tests            # needs the owner's real sample PDFs, see below
dotnet publish src/InvoiceCreator -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish
dotnet build src/InvoiceCreator.Android            # APK: bin/Debug/net10.0-android/InvoiceCreator-<version>.apk
```

- Version `major.minor.build.revision` is in `Directory.Build.props` for both apps; raise the last digit for every build the owner gets, higher ones only when the owner says.
- Output: `publish/InvoiceCreator.exe`, one file, needs the .NET 10 Desktop Runtime. Close the running app first.
- `dotnet publish` has no `--no-incremental` switch. `dotnet clean -r win-x64` fails unless a restore for that RID ran last.
- Tests read the bank forms in `<Desktop>/job/srb/invoice/2026-11` and `2026-12` (`*empty.pdf`), the template and
  the contract. They write only to `bin/.../out`, `bin/.../ui`, `bin/.../ui-mail` and temp folders. Elsewhere those tests fail.
- After a UI change look at the screenshots in `tests/InvoiceCreator.Tests/bin/Debug/net10.0-windows10.0.19041.0/ui`, `ui-mail` and `ui-en`.

## Architecture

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
  Drive.cs                     the few Google Drive calls used: list, download, create, upload
  DriveSync.cs                 two-way sync of the Drive folder InvoiceCreator (phone); conflicts wait for the owner
  Shared.cs                    settings, Zenmoney state and signatures in the hidden Drive app folder
  GmailBase.cs                 IMailbox over the Gmail API; each app supplies the sign-in
  L.cs                         window language: list of languages, translation
  Languages/*.resx             one file per language, the key is the Russian text
src/InvoiceCreator/            WPF app, net10.0-windows10.0.19041.0
  App.xaml.cs                  loads Settings, opens MainWindow
  MainWindow.xaml(.cs)         all views, styles and theme colours; code-behind, no MVVM
  Signatures.cs                signature library: list, import of a scan (removes paper, crops)
  BalanceChart.cs              balance by day as a drawn element, shows day and sum under the mouse
  ZenmoneyView.xaml(.cs)       the Zenmoney tab inside Accounts: account matching, send; CSV fallback. The token is set in settings
  PdfPages.cs                  PDF pages as images through Windows.Data.Pdf
  GmailBox.cs                  desktop Gmail sign-in, encrypted key store
  MainWindow.Mail.cs           mail check, drafts, sending, mail settings
  MainWindow.Cloud.cs          sharing the settings with the phone
  TExtension.cs                XAML markup extension local:T
src/InvoiceCreator.Android/    phone app, net10.0-android, native views built in code (plan in `.github/plans/`)
  MainActivity.cs              Google sign-in, sync, navigation
  Create.cs, Zen.cs            review and creation of documents, sending to the bank, Zenmoney
  Cloud.cs                     phone Gmail sign-in, font resolver
  Screens.cs, Ui.cs            screens and their building blocks, from `design/concepts/4-zenmoney.html`
tests/InvoiceCreator.Tests/    xUnit: DocumentsTests, MailTests, StatementTests and OnlineTests (logic), WindowTests (whole UI flow, screenshots), LanguageTests
design/                        BRIEF.md, concepts/ (chosen: 1-flow), make_icon.py -> app.ico; work/ is Codex scratch
publish/                       release exe
```

### Views

A strip on the left opens inflows, accounts and settings. `MainWindow` switches five views with `ShowView`; `PreviewView` is a pane to the right of the inflow or the account: `ArchiveView` (start page: tree of inflows, one inflow with its letters,
documents and the draft to the bank), `AccountsView` (tabs: accounts, Zenmoney), `UploadView`, `ReviewView`, `SettingsView`. `ShowHome` opens what needs action first,
or `UploadView` when there is nothing to show.

### Dependencies

XAML reaches Core types through the `core:` namespace. No DI container: `App` passes `Settings` to `MainWindow`; `Documents` and `Archive` are static.
Packages: PdfPig 0.1.16 (reading), PDFsharp 6.2.4 (writing), Google.Apis.Gmail.v1 and MimeKit (mail).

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

### Storage

- Settings: `%APPDATA%/InvoiceCreator/settings.json`; a corrupt file is copied to `.bak` and defaults are used.
- Signatures: `%APPDATA%/InvoiceCreator/signatures/*.png`; each profile stores one path for the bank form and one for the invoice.
- Zenmoney: `%APPDATA%/InvoiceCreator/zenmoney.bin` (DPAPI): token, account matching, ids already sent.
- Phone settings: `shared.json` and `signature-*` in the Drive `appDataFolder`; document paths relative to the folder
  `InvoiceCreator`. Windows: `drive/` (DPAPI token) and `shared.last`. The phone keeps them in memory, signatures and a
  mirror of the documents in its private files, and rewrites only the Zenmoney part.
- Gmail keys: `%APPDATA%/InvoiceCreator/gmail/client.bin` and `gmail/<address>/user.bin`, encrypted with DPAPI for the current Windows user.
- Personal account: `Bank.PersonalFolder`, default `<first client OutputRoot>/Personal account/`. The list has no balances:
  the balance is counted from zero and overlapping periods are merged (`BankAccount.FromLists`).
- Documents: `<profile OutputRoot>/yyyy-MM/`. A further inflow in that month goes to `yyyy-MM - CLIENT - NUMBER/`.
- `<profile OutputRoot>/Statements/`: statements without an inflow (`.pdf` and `.eml`) and `zenmoney.json`.
- `From bank/`: original bank PDF (`... - empty.pdf`), statements, letters (`yyyy-MM-dd HHmmss - ... .eml`).
- `To bank/`: filled form, invoice, contract, annexes, sent letters (`.eml`), anything the user adds.

## Key Lessons Learned

Full list: `.github/decisions/lessons.md`.

- PDFsharp stays pinned at `[6.2.4]`: 6.5+ is AGPL and throws a licence exception.
- The bank form shifts between months. Position text from anchor words, never from fixed Y coordinates.
- A passing test did not prove the signature was drawn. Render the PDF and look at it.
- Store Python redirects `%APPDATA%`. Write app settings with bash or PowerShell, not with Python.
- A XAML style and a brush must not share a resource key.

## Git Workflow

The folder is a git repository on `master` with no commits yet; the owner's branch is `main`. Exclude `bin/`, `obj/`,
`publish/` and `design/work/`, work on branches, and commit or push only when the owner asks.

## End-of-Feature Checklist

- [ ] All tests pass; changed screens checked in both themes and at 800x600
- [ ] Filled PDFs rendered and looked at if `Documents.cs` changed
- [ ] The owner's folders and `%APPDATA%/InvoiceCreator` are not modified by tests
- [ ] Exe republished and started once
- [ ] `CLAUDE.md` and `.github/` updated, lesson recorded if there is one

## Agents & Skills

| Skill (user-scoped, `~/.agents/skills/`) | Use here |
|---|---|
| `orchestration` | Start a Codex worker, e.g. for design work the owner assigns to Codex |
| `impeccable`, `design-taste-frontend` | UI critique and polish |
| `ponytail`, `ponytail-review` | Smallest complete change, review for excess |
| `update-project-docs` | Keep these documents in sync |

No project-scoped agents or skills exist.
