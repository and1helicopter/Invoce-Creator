# Total balance, account numbers, translation in the chat (2026-12-28)

- Badges say EUR and RSD. The euro account shows the payment number from the IBAN (checksum verified) instead of the bank's internal one.
- Total of all accounts in EUR or RSD at the NBS middle rate. The choice is not remembered between starts.
- Translation appears under the letter, names and numbers are masked. Checked against the real service with an invented letter only.
- WebView2 with Google Translate was not used: an extra package and a foreign page inside the window.
- Tests replace `Online.Get` in a module initializer and never use the network.
