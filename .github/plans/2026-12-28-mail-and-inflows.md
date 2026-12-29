# Mail and inflows as one flow

Status: approved and implemented 2026-12-28. Only the check with the real mailbox (step 6) is open.
The letters became a chat instead of being listed per section (owner, 2026-12-28).
Linking differs from the first idea below: see "Mail" in `architecture/conventions.md`.

## Goal

One inflow shows the whole story: the bank's letter, the documents we made, the answer we sent. On start the app checks the
mail and says that a new letter has come. The owner creates, checks and sends the documents without leaving the app.

## Model

An inflow stays a folder on disk. Letters are stored in it as `.eml`, so there is still no database.

```
2026-12/                      name rules unchanged (yyyy-MM, yyyy-MM - CLIENT - NUMBER)
  Из банка/                   letters (.eml), original form (... - empty.pdf), other files from the bank
  В банк/                     filled form, invoice, contract, annexes, sent letters (.eml)
```

- Old months stay where they are. In a flat folder `*empty.pdf` counts as incoming, everything else as outgoing.
- Link between folder and Gmail thread: the `Message-ID` inside the stored `.eml`. No separate index.
- Old inflows have no `.eml`. Match them by content: the PDF attached to a letter equals the stored `*empty.pdf` byte for byte.
  If that fails, compare invoice number and amount from `BankNotice` and ask the owner to confirm.
- State is derived: letter without invoice = new; invoice without sent letter = ready to send; sent letter = sent; newer
  bank letter after ours = the bank replied.

## Mail check

One operation, `sync`, runs on start, on "Обновить" and after sending:

1. Find threads from the addresses in the profiles.
2. In a linked thread, save every message that the folder does not have yet. This covers the bank's replies, our sent
   letter and answers written directly in Gmail. Files get unique names, nothing is overwritten.
3. An unlinked thread with a PDF that `BankNotice` accepts is a new inflow: show it on top of the list. Nothing is written until
   the owner creates the documents.

Without a connection the archive works as before and the status line says that the mail was not checked. The check must never
open a browser for sign-in by itself. Reading the sent letter back from Gmail also restores it if saving failed after sending.

## Contractor profile

`Client` gets the mail settings: mailbox, sender addresses, recipients, copy, text of the letter. Global `BankEmails` moves into the
profiles on load. Empty recipients mean "answer the sender", as now. Several profiles may share a bank address: the payer
in the form decides which profile is used.

`GmailBox` already takes a folder, so each account gets its own key folder. `IMailbox` is the place for a non-Gmail provider. A bank with
another form needs new code in `BankNotice` and `Documents.FillNotice`; no interface for it until there is a second form.

## Screen

`ArchiveView` and `MailView` become one page.

- Left: "Требуют действия" (new letters, ready to send, bank replied), then months.
- Right: the inflow in three sections: "Пришло из банка", "Документы", "Отправлено в банк". Each lists its files and
  has its own "Добавить". The unsent answer is edited in the third section.
- Files open in a preview inside the window, rendered by Windows (`Windows.Data.Pdf`, no second PDF library).
  This reverses the entry in `rejected.md`. "Открыть" in the default viewer stays.

## Copies

The inflow folder is self-contained, so a copy is a copy of folders. Settings get a list of target folders. After each change
the app copies new and changed files there, one way, and never deletes in the target.

- Google Drive: a folder of Google Drive for desktop. The Drive API (`drive.file` scope) only if the owner does not want to install it.
- Second place: any other folder or an external disk. The current document folder is inside the OneDrive directory.

## Steps

- [x] 0. Read the real letters: senders, subjects, one or several inflows per thread, attachments, what the owner answers and to
      whom, the Gmail label in use. Correct this plan.
- [x] 1. Storage: two subfolders, reading of old folders, `.eml`, profile mail fields with migration, tests
- [x] 2. Mail: `sync`, linking of old inflows, several accounts, tests with `FakeMailbox`
- [x] 3. One page instead of archive and mail, new letters on top, sending from the inflow
- [x] 4. Preview
- [x] 5. Copies to target folders
- [ ] 6. Check with the real mailbox: sign-in, sync, one letter to the owner's own address before any letter to the bank
- [x] 7. Update `CLAUDE.md`, `conventions.md`, `rules.md`, `rejected.md`, `identity.md`; publish the exe

## Not included

Background check while the app is closed, automatic sending, restoring from
copies inside the app.
