# Android app and shared storage

Status: scope decided by the owner 2026-12-29. The phone app is `src/InvoiceCreator.Android`.
Status of each step is under Steps.
The APK goes to the phone through Google Drive (folder `InvoiceCreator APK`), no USB debugging.

## Decisions (owner)

- Android does everything the Windows app does.
- Shared storage is Google Drive for now; an own server is likely later.
- The only sign-in is the Google account. A new device gets the settings by itself after it.
- Settings live in the hidden Drive app folder (`appDataFolder`, scope `drive.appdata`): clients, banks, owner,
  company, signatures, and the Zenmoney token, account matching, `Sent` and `Apart`. This changes rule 6.
  Whoever takes over the Google account gets the Zenmoney token too, so 2-step verification matters.
- Documents stay in an ordinary Drive folder. Google tokens stay on each device.
- The Zenmoney-like design applies to both Android and Windows.

## Shape

- `src/InvoiceCreator.Core` (`net10.0`): BankNotice, Documents, Archive, Mail, Statement, Zenmoney, ZenmoneyApi,
  Online, Settings, Backup, L and the languages. Shared by both apps.
- `src/InvoiceCreator` stays WPF. `src/InvoiceCreator.Android` uses native Android views (no MAUI: not installed, not needed).
- Written per platform: UI, Google sign-in, key storage (DPAPI / SecureStorage), PDF pages, signature import, balance chart.
- Documents: folder `InvoiceCreator` in My Drive. Paths in the settings are relative to it.
- Windows reaches the documents through Google Drive for desktop (find the folder automatically) and needs its own
  Drive calls only for the app folder. Theme, language and the folder location stay local.
- The Windows OAuth client is built into the exe from an ignored file, so no JSON file is chosen by hand.
- Settings on a new device: the Google copy is taken. Local settings that differ: ask which to keep.
- A profile whose mailbox is another account needs one more Google sign-in on each device.
- Android keeps a local mirror, so `Archive.Scan` works unchanged. `DriveSync` is the only class that knows about
  Drive; an own server replaces it.

## Sync rules (Android)

- Compare each file with the state of the last sync (Drive id and hash).
- Changed on one side: copy. Changed on both: ask which to keep, never merge or overwrite silently.
- Deletions go to the Drive trash or apply to an unchanged local file only. Nothing is deleted for good.
- Before sending to the bank, both apps check the mail first, so a letter sent from the other device is seen.
- Zenmoney ids are a hash of the operation, so two devices do not create duplicates.

## Risks to settle first

- Check that the Windows and Android OAuth clients of one project see the same `appDataFolder`.
- Drive access needs the full `drive` scope: `drive.file` does not see files made by Drive for desktop.
- Sign-in on Android needs an Android OAuth client (package name and SHA-1) and Play services.
- `Documents` uses Windows Arial. Android needs a bundled font with a font resolver (Liberation Sans fits by metrics;
  check the licence, rule 9). The filled PDF must be rendered and compared.
- The PC has the `android` workload, SDK 35/36 and a JDK (from Visual Studio), but not `maui-android`.
- Target phone: Pixel 3a, Android 12 (`SupportedOSPlatformVersion` 31). Package name `app.invoicecreator`.

## Steps

- [x] 1. Spike on the phone: sign-in and listing the folder work, the bank form is filled. The signature was missing on it; not explained.
- [x] 2. Mock-ups in the Zenmoney style: `design/concepts/4-zenmoney.html`, the owner said to continue.
- [x] 3. Extract Core; Windows behaviour and tests unchanged.
- [ ] 4. Windows: documents moved to the Drive folder, "Phone settings" uploads to the app folder. Still open: the built-in
  OAuth client (now the Gmail `client.bin` is used) and finding the Drive folder automatically.
- [ ] 5. Android read: built, awaiting a check on the phone.
- [ ] 6. Android full cycle and Zenmoney: built as 0.1.0.1 (2026-12-29), not tried on the phone. Still open: a second
  mailbox account, editing settings, picking annexes.
- [ ] 7. Windows redesign.

First check with 0.1.0.1: the phone sees what Windows wrote to `appDataFolder`; the signature is on the filled form.
