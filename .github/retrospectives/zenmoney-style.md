# Zenmoney style, balance chart, transaction history (2026-12-28)

- Whole window restyled after Zenmoney's public screens: left strip instead of the header, new colours, round icons, large amounts.
- Accounts got a balance chart with periods, totals and a history by day. Everything is computed from the statements on disk.
- The chart is one `FrameworkElement` with `OnRender`; no chart library was added.
- Checked with invented statements in tests and once with a temporary copy of real ones.
- An edit script named `re.py` shadowed Python's own `re` and stopped halfway. Do not name scripts after standard modules.
- Not checked: hovering the chart with a real mouse.
