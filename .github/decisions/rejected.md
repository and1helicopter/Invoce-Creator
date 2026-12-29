# Rejected approaches

| Approach | Reason |
|---|---|
| PDFsharp 6.5+ | AGPL or paid licence, checked at run time |
| Fixed coordinates for the bank form | The layout shifts by about 10 pt and breaks pages differently each month |
| Filling AcroForm fields and keeping the form | The recipient could edit the invoice |
| IMAP with an app password | Google advises against app passwords and revokes them with every password change |
| Google Drive `appDataFolder` for documents | Hidden from the owner and deleted when the app is removed from Drive |
| OCR | The bank PDF has a text layer |
| Database or index for the archive | It would drift from the folders the owner also edits in Explorer |
| Nested folders month/client/inflow | The owner's existing `yyyy-MM` folders would have to move |
| MVVM framework, DI container | One window and static logic do not need them |
| Linking letters by Gmail thread | Notices of different months share one thread, our answers are in another |
| Google Drive API for copies | Google Drive for desktop gives a normal folder; one copy mechanism serves every place |
| Design concepts "Лист" and "Реестр" | The owner chose "Маршрут" |
