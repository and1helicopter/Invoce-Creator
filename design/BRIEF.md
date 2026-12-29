# Task: three minimalist design concepts for a small Windows desktop app

Deliverable: `design/concepts/` with three distinct visual directions the user will choose from. Concepts only, no app code.
You may create/edit files ONLY under `design/`. Do not touch `src/`, `tests/` or anything else (another agent works there).

## The app
"Invoice Creator", personal tool of one freelancer in Serbia. Used once a month for about a minute.
UI language: Russian. It will be implemented in WPF (.NET 10), so every element must be feasible with plain XAML
styles: solid fills, borders, corner radius, vector icons, system or freely bundled fonts. No blur/glass effects.

One window, about 960x680, resizable down to 800x600. Flow:
1. Empty state: drop zone for the bank PDF ("Перетащите PDF от банка" + button "Выбрать файл").
2. Review state: recognised, editable fields: Номер инвойса, Дата инвойса, Период с, Период по, Сумма, Валюта,
   Дата письма банка, plus the target folder and the list of files to be created. Primary button "Создать документы".
   Include one inline validation error example.
3. Done state: list of three created files, button "Открыть папку", the e-mail text (Serbian, about 6 lines) with
   button "Скопировать текст", and "Новый документ".
Also a compact settings view: four path pickers (Шаблон инвойса, Договор, Папка для документов, Подпись PNG) and
a theme switch (Светлая / Тёмная).

Use fictional sample data: invoice 3, 15.01.2027, 01.01.2027 - 31.01.2027, 5 000,00 EUR, letter 25.01.2027, folder 2027-01,
company ACME LIMITED, sender PETAR PETROVIC PR.

## What to do
1. Study minimalist directions suitable for a small desktop utility (e.g. Swiss/typographic, Fluent-native, warm paper/
   editorial, monochrome utility, others) and pick the three strongest that differ in typography, layout AND colour,
   not just accent colour. Avoid generic AI looks (purple gradients, cards inside cards, decorative stats).
2. For each: a self-contained `design/concepts/<n>-<slug>.html` (no network requests) showing all states in both
   light and dark themes. Text contrast at least 4.5:1, visible keyboard focus, no overlapping or clipped text.
3. For each, render PNGs with a local headless browser (Edge or Chrome): `<n>-<slug>-light.png` and
   `<n>-<slug>-dark.png`, each showing the review state at 960x680, and `<n>-<slug>-overview.png` with all states.
   Open the PNGs and fix what looks wrong.
4. `design/concepts/README.md` in Russian: for each concept its idea, pros, cons, fonts, and a token table
   (light and dark hex values, radii, spacing, font sizes) ready to copy into XAML; then your recommendation.

Report: the file list, a one-line description of each concept, your recommendation, and anything not verified.
