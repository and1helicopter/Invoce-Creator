# Conventions and implementation

## Reading the bank letter

PdfPig returns words. `BankNotice.Lines` groups them by rounded baseline, so each visual line becomes one text line for the
regular expressions. Amounts there use the format `EUR 1,234.56`. A filled form contains `1234,56 EUR`, and
that difference is how an already filled file is rejected. The archive passes `allowFilled: true` to read it anyway.

A missing invoice number or date is `null`, not an error: the review page shows a warning and the user fills it in.

## Filling the bank form

The form has no fields. `FillNotice` finds anchor words and draws relative to their baseline:

| Anchor | Row |
|---|---|
| first `Redni` | statistics table, first row |
| `Neto` | net amount |
| second `Redni` | invoice table, first row |
| `Mesto` | place and letter date, on any page |

X positions are column centres and constant; only Y moves between months. Unexpected anchor counts raise a `UserException`
instead of drawing in the wrong place. The signature goes on the line above "Pečat i potpis", placed relative to `Mesto`:
the bank requires it and compares it with the signature card (KDP karton).

## Filling the invoice

The template is one PDF per client with the AcroForm fields `invoice_no`, `invoice_date`, `service_period`,
`period_description`, `amount_line` and `amount_total`. `FillInvoice` draws the values at the field rectangles and removes the
form, so the result is not editable. Client details, contract date and currency are static text in the template: a new contract
or currency needs a new template. `Validate` blocks a currency the template does not contain.

`DrawSignature` draws the optional PNG: `Client.NoticeSignaturePath` on the bank form, `Client.SignaturePath` on the invoice.

## File names

`Documents.FileNames` and the `contents` array in `Documents.Create` must keep the same order.
`Archive.ParseInvoice` depends on `Invoice No. {number} - {client}.pdf`; change both together.

`Documents.FilePaths` gives the full paths: the original goes to `From bank`, the rest to `To bank`. A folder that already has an invoice
at its top level is an old flat month and stays flat (`Archive.OutgoingFolder`), otherwise refilling would leave two invoices.

`FolderName` returns `yyyy-MM` unless that folder already has a different invoice; then `yyyy-MM - CLIENT - NUMBER`.
The bank form has the same name for every inflow, so sharing a folder would overwrite it.

## Archive

An `Inflow` is one invoice file in a folder whose name starts with `yyyy-MM`. A month folder without an invoice is shown
under "Прочее". Selecting a month or client shows all inflows below it. `InflowDetails.Load` parses PDFs, so it runs in
`Task.Run`; `shownNode` discards results of an outdated selection. Only the current `OutputRoot` of each profile is scanned.

## Refilling

"Перезаполнить" in the archive (`MainWindow.Refill`) loads the `*empty.pdf` of the inflow folder into the review page. Number and
client come from the archive, dates and amount from the bank letter, so earlier manual edits must be repeated; a warning says so.
The set is written to the same folder and the original letter is left alone. After a change of number or client the old
invoice is deleted, because the archive would show it as a second inflow; the confirmation names it. If the invoice month changes,
the set goes to the folder of the new month and the old folder stays.

## Profiles and settings

`Client` is mutable on purpose: settings fields bind to it directly. The settings page edits `Settings.Copy()`;
"Сохранить" validates and replaces the settings, "Отмена" drops the copy. `Settings.Parse` moves the former shared
`OutputRoot` and `SignaturePath` into each profile
and copies `SignaturePath` to a missing `NoticeSignaturePath`. New properties need a default value so that old files still load.

## Signatures

`Signatures.Import` turns a PNG or JPG into transparent ink: paper level and ink colour come from the image, edge brightness becomes
alpha. An image that already has transparency is only cropped. It assumes even lighting. The settings page fills the
signature list while no profile is selected; otherwise resetting the ComboBox would write an empty path into the profile.

## Mail

`GmailBox` requests `gmail.modify`: read, send and set labels, without permanent deletion. The owner creates a Google project in Personal mode (no verification, no
7-day token expiry) and picks the Desktop client JSON once; the client file is shared by all mailboxes, each address has its own token.
Remote images of HTML letters are never loaded. The check never opens a browser: a mailbox that is not connected is only reported.

How the bank writes (seen in the real mailbox on 2026-12-28):

- Notices of different months have the same subject, so Gmail puts them into ONE thread. Never link by thread.
- Our documents go out as a new conversation; the bank's questions and our answers stay in that one.
- Statements come from another sender, one letter each. The statement that contains the payment reference proves the credit.

`Mail.Owners` therefore links a letter by, in this order: the payment reference `Za predmet` in an attached form, `In-Reply-To`/`References`
against the stored letters, the invoice file name (our letters), the reference inside the attached PDF (statements).
Any other bank letter is listed under "Другие письма банка", in memory only. A letter with an unfilled form and no owner becomes a `NewLetter`.

Letters are searched by address in the whole mailbox, never by label. After the check `MoveLetters` puts the letters that lack
`Client.MailLabel` into that label and takes them out of the inbox. A failure there does not hide the letters. `Mail.LabelKey` makes
"Preduzetnik SRB" and `preduzetnik-srb` the same name.

Letters are stored as `.eml`; `Message-ID` prevents a second copy. The time in the file name defines the order and
`Archive.State` follows from the last letter: bank = needs action, ours = sent, statement = credited.
After sending, the letter is read back from Gmail; if that fails, `justSent` hides the draft and the next check stores the copy.

The inflow page shows all its letters as a chat, the bank on the left and we on the right, without quoted history
(`Mail.Visible`); the draft is at the end and the page scrolls to it. The full letter is in the `.eml`.

A reply stays in the thread only with the same `threadId`, a matching subject and `In-Reply-To`/`References`; `Mail.Build` sets them.
Recipients come from the profile. Drafts live in `drafts` until the app closes; `Busy` disables the window while sending.
Tests use `FakeMailbox`; the real Gmail connection can only be checked with the owner's account.

### Linking letters

`Mail.Owners` decides in this order: payment reference in a readable form, our invoice file name, letter links in both directions
(`KnownInflow.MessageIds` and `Mentions`), payment reference inside a statement. `Sync` repeats the link step until nothing new is found,
so a letter whose form is only a picture is found through the later letters that mention it. The rest is listed as "Письма без прихода",
where the owner assigns a letter by hand (`AttachLetter`). `Mail.Query` searches our letters to `SendTo` and to `NoticeFrom`,
because "Reply" in Gmail goes to the sender's address.

"Перевести" shows the translation under the letter. `Online.Translate` uses the free MyMemory API: 500 bytes per request, 5000 characters
a day, no key. MyMemory stores what it receives, so client names, the owner's name, the names in From and To, e-mail addresses and every token with a
digit are replaced by `[n]` first and put back afterwards. A paragraph whose marks come back damaged stays in the original.

## Accounts

`Statement.Read` knows two layouts: foreign currency (text lines) and dinar (columns by left offset, rows by the nearest row number).
The movements must lead from the opening to the closing balance, otherwise it throws. In the dinar layout "Obr. naknada" under an amount
is informative, the bank books the fee as its own row. A statement that confirms an inflow stays in the inflow folder, all others go to
`Statements`; `Accounts.Load` reads both and drops duplicates. `BankAccount.Gaps` reports a missing statement.

**Returns and cash.** `Accounts.MarkReturns`: a `povraćaj` credit and the equal debit up to 14 days before it are `Returned`
(kept in history, out of turnover and Zenmoney). `Zenmoney.Moves`: a cash withdrawal and an equal `Uplata na tekuci` on a personal
account within 3 days are one transfer unless the owner split it (`ZenState.Apart`). One deposit per withdrawal, no sums of parts.

**Banks.** `Settings.Banks` groups accounts: business (client profiles, `Client.Bank` = bank id, unknown id = first bank; statements
from their folders) and personal (statements the owner uploads or drops on the accounts page). The personal list is a third
layout, recognised by the bank address and the account line. Its Cyrillic text layer is broken, so only Latin text, numbers and
columns are read; rows with different statuses are rejected. No balances: counted from zero; overlapping uploads keep the
largest number of identical operations seen in one file. Roots of different banks must differ.

The accounts page is built from the same files. `Balances` gives one point per day: the closing balance on the date of a statement, unchanged
until the next one, so days without a statement are a flat line. A movement dated before its statement moves the chart only on the
statement date. `History` groups movements by day, `Turnover` sums them for the chosen period, which ends at the last statement, not today.
`Operation.Kind` comes from the bank's words and only selects the icon and the label.

Direct send (`ZenmoneyApi`): token from zerro.app/token, `/v8/diff`. Transaction ids are a hash of account, date, amount, texts and the
number among identical ones. No repeats: every side of a move is checked on its own, by id (never resent: it would overwrite edits
or restore a deleted row) or by date, account and signed amount on the server. Ids of both sides and of matched ones are remembered. Nothing is sent before the preview on the tab is confirmed. Tests use
`FakeZenmoney`; set `ZenmoneyView.Folder` and `.Post` before using it.

CSV (`Zenmoney.Csv`, fallback) is what zenmoney.ru imports: no header, `;`, `dd.MM.yyyy`, decimal comma, 8 columns listed in the export window.
Accounts are matched by name (`Zenmoney.Title`); there is no duplicate detection, hence the start date.

`zenmoney.json` has the shape a Zenmoney plugin returns (`accounts`, `transactions` with `movements`, see `src/types/zenmoney.ts` in
zenmoney/ZenPlugins). Dates are `yyyy-MM-dd` strings, the plugin has to turn them into `Date`. A currency sale is one transaction with two
movements. A plugin can read the file through `ZenMoney.pickDocuments`.

The total uses the middle rate of the National Bank of Serbia from `kurs.resenje.org`, asked once a day. Without a rate the total is a dash, never an old sum.
`BankAccount.Number` is the payment number. Foreign currency statements print an internal number, so it is taken from the IBAN; `Last.Account`
stays the key for grouping, file names and the Zenmoney id.

## Copies

`Backup.Run` copies new and changed files one way and never deletes in the target. A target inside a document folder, or around it, is
rejected on saving the settings. Windows uses Google Drive through the folder of Google Drive for desktop; its own API calls go to the app folder only.

## Phone

`DriveSync` keeps a manifest of the last sync and never deletes in Drive. `Shared.Sync` (Windows) takes the side that changed
alone and asks when both did; `Shared.KeepZen` (phone) replaces only the Zenmoney part of `shared.json`. The phone syncs
and checks the mail again before creating documents or sending, and never retries a send.

## Window language

Russian texts stand in the code and are the keys: `L.T("...")`, `L.F($"...")` for texts with values, `{local:T '...'}` in XAML.
Translations are in `Languages/<culture>.resx`, embedded into the exe. **To add a language**, copy `en-GB.resx` to for example
`sr-Latn-RS.resx`, translate the values and build: the settings list finds the file by itself. The culture also sets the date format, so use
a full name (`en-GB`, not `en`). `LanguageTests` checks every file for missing, extra and empty texts and for the `{0}` placeholders.
`Settings.Language` holds the culture name; an unknown one means Russian.
Saving another language opens a new window, because XAML texts are read once. Not translated on purpose: documents, the letter to the bank
and names on disk (`From bank`, `To bank`, `.eml` names), because the archive reads them. State constants stay Russian and are translated for display.
Amounts are typed and shown as `1 234,56` in both languages.

## UI

- `ApplyTheme` runs again on `Loaded`: a `ThemeMode` set before the window is shown does not style the controls.
- `ThemeMode` (experimental, `WPF0001` suppressed) styles standard controls. `ApplyTheme` puts the brushes from `Colors` into
  the window resources; use them through `DynamicResource`.
- The look follows Zenmoney (no logo or images copied): white page, pale lavender fill for secondary buttons and selected rows, 8 px bands
  between sections, large amounts, round icons, red only for the open section and "needs action", green for money received.
- Corner radius is 10; `ControlCornerRadius` in the window resources gives the same to the standard lists and date fields.
- `ArchiveNode.Status` is the untranslated state; the tree icon and colour are chosen by it.
- Dialogs are passed in as `Func<string, bool> confirmOverwrite`, so tests can answer them.
- Event handlers wrap work in `Try`; unexpected errors also end up in the message bar.
- Messages, statuses and letters use the read-only `TextBox` styles `CopyText`, `CopyTitle`, `CopySubtitle`, `CopyMuted`, so the owner
  can copy them. Bind their `Text` with `Mode=OneWay`. File drop uses `Preview` events, because a `TextBox` rejects files itself.
- Icons are Segoe Fluent Icons glyphs. WPF projects do not import `System.IO` implicitly.

## Tests

`WindowTests` runs the real window on an STA thread with a `DispatcherSynchronizationContext`, goes through the flow in both
themes and saves screenshots: `ui` for documents and settings, `ui-mail` for the way from a bank letter to the credited money. It passes its own `Settings` and a fake save action, so user settings stay untouched.
`DocumentsTests.Recreates_real_months` loads the machine's saved settings to check the signature as well.
