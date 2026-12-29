# Rules

1. The archive is derived from folders and file names; no second store.
2. Existing files are replaced only after confirmation.
3. The original bank PDF is stored byte for byte next to the filled one.
4. What came from the bank and what goes to the bank are kept in separate subfolders (decided 2026-12-28). Old months are not moved.
5. Folder and period follow the invoice month, not the month of the letter.
6. The signature is the owner's data: it is kept in `%APPDATA%/InvoiceCreator`, the hidden Drive app folder and the phone's
   private files only, is optional and never enters the repository.
7. Tests never write to the owner's document folders or settings.
8. Mail is sent only after a confirmation that names recipients and attachments; an unconfirmed send is never retried automatically.
9. Check a dependency's licence before adding or upgrading it.
10. Mail addresses are set only in the settings.
