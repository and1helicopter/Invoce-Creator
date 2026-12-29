# Initial release (2026-12-26)

There is no git repository, so this file is named after the task instead of a branch.

## What was done

- App that fills the bank form, creates the signed invoice, stores the set by month and prepares the e-mail text.
- Client profiles with their own template, contract, annexes, folder, signature and service code.
- Archive: month -> client -> inflow -> documents, with adding of further files.
- Light and dark theme based on the concept the owner chose from three made by Codex (`gpt-6.3-astra`).
- Release 1.0.0 in `publish/`, 18 tests.

## How it was solved

Fields and coordinates came from comparing the owner's empty and filled samples. The logic was finished and tested on real
forms before the UI. Each later request extended the same few files.

## What could be better

- Not tested by hand: drag and drop, clipboard, file dialogs, opening documents by click.
- A second client was only tested with invented data on the existing template.
- Tests need the owner's files; synthetic sample PDFs would make them portable.
- The e-mail text is the same for all clients, and the owner's name and city are constants in `Documents.cs`.
- Changing a storage folder does not move old documents.

## Durable lessons

Recorded in `../decisions/lessons.md`.
