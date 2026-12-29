# Lessons

- **Check the licence before the version.** The newest PDFsharp compiled and failed at run time with a licence exception. Pin the
  last MIT version with an exact range.
- **Green tests are not a correct document.** The first signature run passed while the invoice had no signature. Assert the
  visible result and render the PDF.
- **Microsoft Store Python redirects `%APPDATA%`** to its package folder, so files written there are invisible to the app.
- **Compare several real samples.** Only two months side by side showed that the bank form moves.
- **Shared file names collide as soon as there is a second item.** Check names whenever something becomes "several".
- **When a shared setting moves into profiles, migrate the old file** and test the migration.
- **WPF resource keys are one namespace.** A style and a brush both named `Muted` failed only at run time.
- **`async void` in a window needs a `DispatcherSynchronizationContext`**; tests must set it on their STA thread.
- **Look at the screenshots after every UI change.** Clipped button text passed all tests and showed only in the images.
- **Read the exit code of `dotnet publish`.** After a failed publish the old exe still starts and looks fine.
- **A test must not move files the app reads in the background.** The refill test moved a PDF while the archive was loading it and
  failed with "file in use". Each test gets its own folder.
- **Read real letters before designing the link.** The plan linked by Gmail thread; the mailbox showed two months in one thread and our
  answers in another. The payment reference in the PDFs was the reliable key.
- **Test the failure after success.** "Sent, but the copy was not saved" revealed a draft that never came back for the bank's next question.
- **Start the test window the way the app does.** Tests switched the theme after `Show`, so nobody saw that the real app started with old-style
  controls. Capture the published exe as well.
- **Check a mail query against the whole mailbox.** The bank reads one address and writes from another, so our Gmail replies were never found.
- **A PDF form can be a picture.** Its text has no payment reference; link such a letter through its neighbours.
- **The keyless Google Translate address answers 429.** Do not build on it. The app uses MyMemory.
- **Mask personal data before a free web service.** Our own letters carry the name only in the signature, not in From; a test on the sent text shows it.
