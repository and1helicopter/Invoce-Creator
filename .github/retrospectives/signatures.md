# Signature per use (2026-12-28)

- The owner wanted a signature library and a choice of signature per use. Now each client profile has one signature for the
  bank form (`NoticeSignaturePath`) and one for the invoice (`SignaturePath`), picked from the shared list.
- Old settings files keep working: the single `SignaturePath` is copied into the new bank-form field when that field is missing.
- Checked: 21/21 tests at that stage; the filled bank form was rendered and looked at before the split. After the split the
  documents were not rendered again; only a test covers which image goes into which file.
- Not checked: the owner's document folders were not hash-compared after the signature and mail work.
