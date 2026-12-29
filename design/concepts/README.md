# Invoice Creator

Откройте HTML и прокрутите страницу. Для каждого этапа сначала показана светлая тема, затем тёмная. Кнопки переходов ведут к соответствующему макету. Выбор файлов, проверка и создание документов имитируются. Занятый номер иллюстрирует ошибку, экран готовности показан отдельно.

## 1. Маршрут · Segoe UI

Этапы идут слева направо. Поля и выходные файлы видны одновременно. Привычная навигация помогает после месячного перерыва. Длинные имена потребуют переноса в правой колонке.

[HTML](1-flow.html) · [Обзор](1-flow-overview.png) · [Светлая](1-flow-light.png) · [Тёмная](1-flow-dark.png)

| Ресурс WPF | Светлая | Тёмная |
|---|---|---|
| Background | #f5f8fc | #141c27 |
| Surface | #ffffff | #202c3c |
| Foreground | #162337 | #f1f6ff |
| SecondaryText | #46566b | #b9c8dd |
| Accent | #075db7 | #85c1ff |
| OnAccent | #ffffff | #102033 |
| Divider | #b5c3d3 | #465870 |
| Error | #b51d35 | #ff969e |
| CornerRadius | 6 | 6 |
| PagePadding | 38 | 38 |
| FieldGap | 18 | 18 |
| InputHeight | 41 | 41 |
| TitleSize | 30 | 30 |
| ValueSize | 16 | 16 |
| BodySize | 15 | 15 |
| LabelSize | 14 | 14 |
| ErrorSize | 13 | 13 |
| ButtonSize | 14 | 14 |
| FocusThickness | 3 | 3 |

## 2. Лист · Georgia и Segoe UI

Заголовок и числа набраны антиквой. Горизонтальные линии отделяют реквизиты от списка вложений. Удобно сверять даты в одной строке. Поля с подчёркиванием труднее распознать как редактируемые.

[HTML](2-paper.html) · [Обзор](2-paper-overview.png) · [Светлая](2-paper-light.png) · [Тёмная](2-paper-dark.png)

| Ресурс WPF | Светлая | Тёмная |
|---|---|---|
| Background | #faf5ea | #241f1b |
| Surface | #fffcf6 | #302923 |
| Foreground | #342b24 | #f8eddb |
| SecondaryText | #695446 | #d6c4ac |
| Accent | #834121 | #f4b788 |
| OnAccent | #ffffff | #291c12 |
| Divider | #b8a590 | #756557 |
| Error | #a21b27 | #ff9b95 |
| CornerRadius | 2 | 2 |
| PagePadding | 58 | 58 |
| FieldGap | 26 | 26 |
| InputHeight | 41 | 41 |
| TitleSize | 36 | 36 |
| ValueSize | 21 | 21 |
| BodySize | 15 | 15 |
| LabelSize | 14 | 14 |
| ErrorSize | 13 | 13 |
| ButtonSize | 14 | 14 |
| FocusThickness | 3 | 3 |

## 3. Реестр · Bahnschrift, Consolas и Segoe UI

Слева постоянный указатель этапа. Значения стоят в одной колонке, моноширинные цифры удобно проверять сверху вниз. Боковая панель забирает ширину у списка файлов.

[HTML](3-register.html) · [Обзор](3-register-overview.png) · [Светлая](3-register-light.png) · [Тёмная](3-register-dark.png)

| Ресурс WPF | Светлая | Тёмная |
|---|---|---|
| Background | #f7faf8 | #101c19 |
| Surface | #e4efe9 | #1a2d27 |
| Foreground | #102920 | #e5faf1 |
| SecondaryText | #39574b | #b4cec2 |
| Accent | #006348 | #72e3b7 |
| OnAccent | #ffffff | #10241d |
| Divider | #a4bcb1 | #48665b |
| Error | #a91932 | #ff99a7 |
| CornerRadius | 0 | 0 |
| PagePadding | 29 | 29 |
| FieldGap | 12 | 12 |
| InputHeight | 38 | 38 |
| TitleSize | 30 | 30 |
| ValueSize | 15 | 15 |
| BodySize | 15 | 15 |
| LabelSize | 14 | 14 |
| ErrorSize | 13 | 13 |
| ButtonSize | 14 | 14 |
| FocusThickness | 3 | 3 |

## Рекомендация

Я бы выбрал «Маршрут». При запуске раз в месяц полезно сразу видеть текущий этап, папку и результат следующего действия. В узком окне правая колонка сохраняет место для трёх файлов.

Размеры указаны в DIP для 960 × 680, цвета в #RRGGBB. Для 800 × 600 уменьшайте внешние отступы пропорционально ширине окна, высоту полей пропорционально высоте. Размер шрифта сохраняйте. Для фокуса используйте Accent с отступом 3 DIP.
