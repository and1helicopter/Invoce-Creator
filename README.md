# Invoice Creator

A Windows desktop app for an entrepreneur in Serbia who receives payments from foreign clients. It takes the bank's
*Obaveštenje o prilivu* (inflow notice), fills it, creates the matching invoice, sends both with the contract to the
bank and keeps everything in month folders.

![Inflow with the draft letter to the bank](docs/images/1-inflows.png)

## Features

- Finds inflow notices and bank statements in Gmail, or loads a notice from a PDF file.
- Reads the client, invoice number, date and amount, and lets you check them before anything is written.
- Fills the bank form, creates the invoice from your PDF template and places your signature on them.
- Drafts the letter to the bank. Nothing is sent until you confirm the recipients and attachments.
- Shows business and personal account balances from statements.
- Sends operations to [Zenmoney](https://zenmoney.ru) directly or through a CSV file.
- Copies documents to backup folders.
- Russian and English interface.

The archive is plain files on disk, with no database. Uncertain bank data is shown with a warning, never guessed silently.

## Requirements

- Windows 10 (19041) or later
- [.NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) Desktop Runtime to run, SDK to build

The app is built around one workflow and specific bank PDF layouts. Other banks' forms and statements may not be read
without code changes.

## Build

```powershell
dotnet publish src/InvoiceCreator -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish
```

Then run `publish\InvoiceCreator.exe`.

## Getting started

The [user guide](docs/GUIDE.md) covers first-time setup (client profile, invoice template, Gmail access), the monthly
routine, accounts, Zenmoney and the folder layout.

## Data and privacy

Documents stay in the folders you choose. Settings and keys are in `%APPDATA%\InvoiceCreator`; keys and tokens are
encrypted for your Windows user. The app goes online for:

- Gmail: reading and sending mail;
- the National Bank of Serbia: exchange rates;
- MyMemory: translating a bank letter when you ask, without known names, mail addresses and numbers;
- Zenmoney: only if you connect it.

## Tests

```powershell
dotnet test tests/InvoiceCreator.Tests
```

Some tests need real sample bank PDFs, a template and a contract that are not in the repository, so they fail on a
clean clone.

## License

[MIT](LICENSE)
