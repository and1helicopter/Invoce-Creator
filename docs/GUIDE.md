# Invoice Creator: user guide

A Windows app for an entrepreneur in Serbia. It takes the bank's *Obaveštenje o prilivu* (inflow notice), fills it,
creates the matching invoice, sends both with your contract to the bank and keeps everything in month folders.
It also shows your account balances and sends operations to Zenmoney.

All names, numbers and amounts in the screenshots are made up.

## 1. Install

You need Windows 10 (19041) or later and the .NET 10 Desktop Runtime. Building also needs the .NET 10 SDK:

```powershell
dotnet publish src/InvoiceCreator -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish
```

Run `publish\InvoiceCreator.exe`. Choose the language and theme at the bottom left of **Settings**.

## 2. First-time setup

Open **Settings** (the gear), fill in the sections below and click **Save**.

### Your details

**Your name** signs the letter. **Company name** is used in the letter and in the bank form file name.

### Bank and client

Add a bank with **+**. On the **Business** tab, add one profile per client.

![Business settings](images/5-settings-business.png)

| Field | What to put there |
|---|---|
| Name as in the bank letter | The payer name from the inflow notice. The app uses it to pick the profile. |
| Where to keep documents | The root folder for the month folders. |
| Invoice template | A PDF with the form fields `invoice_no`, `invoice_date`, `service_period`, `period_description`, `amount_line` and `amount_total`. Client details and currency are fixed text in it. |
| Contract, Annexes | PDF files attached to the letter. |
| Signature on the bank form / invoice | Optional. **Add** imports a PNG or JPG scan and removes the paper. The bank compares it with your signature card. |

### Mail

In the client profile, under **Mail**, connect your Gmail mailbox. This is done once:

1. Click **Create access**, sign in to the same Google account as your mail, choose the type *Desktop app*,
   click *Continue*, then *Download JSON*.
2. Click **Enable Gmail API** and enable it in the same Google project.
3. Choose the downloaded file and sign in to your mail.

Then set the addresses that send inflow notices and statements, where to send the documents, and optionally a copy
address, a Gmail folder, the letter subject and your own letter text.

### Personal account

On the **Personal** tab you can choose the folder for personal statements. If it is empty, the app uses
`Personal account` inside the documents folder.

![Personal account settings](images/6-settings-personal.png)

### Copies and Zenmoney

**Add folder** under *Copies of the documents* sets a backup target, such as a Google Drive folder. The app copies new
and changed files there and deletes nothing.

For Zenmoney, click **Get a token** (zerro.app), sign in to your Zenmoney, paste the token and click **Connect**.
The token gives access to all your Zenmoney data; it is stored encrypted for your Windows user.

![Your details, copies and Zenmoney](images/7-settings-details.png)

## 3. Monthly work: from the bank letter to the reply

### Get the inflow notice

Click **Check mail**, or **Load bank PDF** and pick the notice you saved.

### Check the data

![Check the data](images/2-review.png)

The app reads the client, invoice number and date, amount and letter date from the notice. The service period is the
whole month of the invoice date. Check every field and any warning at the top, then click **Create documents**.
The list on the right shows which files will be written. The app asks before it overwrites a file.

### Send to the bank

![Inflow with the draft letter](images/1-inflows.png)

Open the inflow, check the letter and the attachments (**Remove**, **Attach file**), then click **Send**.
Nothing is sent until you confirm the recipients and attachments. **Translate** shows a bank letter in your language;
the text goes to the MyMemory service, without known names, mail addresses and numbers.

To change created documents, use **Refill** under the inflow.

## 4. Accounts

![Business account](images/3-accounts.png)

Business statements arrive by mail and appear here after **Check mail**. The total is converted at the NBS rate.

For the personal account, download the *list of transactions* PDF from your bank and click **Upload statement**.
These lists have no balance, so **the balance is counted from zero**. Overlapping periods are merged.

![Personal account](images/4-personal-account.png)

A payment that the bank returned (*povraćaj*, same amount within 14 days) is marked **Returned** and does not count
as money in or out.

## 5. Zenmoney

Open **Accounts → Zenmoney**.

1. Choose the start date.
2. For each bank account, choose the Zenmoney account.
3. Click **Send to Zenmoney**.

![Account matching](images/8-zenmoney.png)

4. Check the preview, then confirm.

![Preview before sending](images/9-zenmoney-preview.png)

Currency exchange becomes a transfer. So does a cash withdrawal followed by a deposit of the same amount to the
personal account within 3 days; **Split** and **Join into a transfer** let you change that.
Operations already sent are not sent again.

### If sending does not work: CSV

Click **Save CSV** and follow the steps shown under the button in the Zenmoney web version.
Zenmoney does not detect duplicates in CSV imports: next time, start from the day after the last imported operation.

## 6. Where your files are

```
<documents folder>/
  2026-12/
    From bank/      original notice, statements, bank letters (.eml)
    To bank/        filled form, invoice, contract, annexes, sent letters
  Statements/       statements without an inflow, zenmoney.json
  Personal account/ uploaded personal statements
```

A second inflow in the same month gets its own folder, `2026-12 - CLIENT - NUMBER`.
The files are the archive: there is no database. Do not rename them, because the app reads their names.

Settings and keys are in `%APPDATA%\InvoiceCreator`.
