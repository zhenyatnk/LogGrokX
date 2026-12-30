# Design

## Context

Порог сворачивания многострочных записей захардкожен в `TextModel`
(`private const int CollapseToLines = 20`), причём только для обычного текста.

Два пути конструктора `TextModel(int, string, bool, TextOptions)`:

- **Plain**: нет структурированных фрагментов → при `sourceLineCount > 21`
  создаётся один диапазон `(20, textLines.Count - 20)` с подстановкой
  `Strings.Format("MoreLines", N)` в `_substitutions`; копирование возвращает
  полный исходный текст (`_plainSource` special-case в `GetDisplayedText`).
- **Structured** (JSON/XML/JSONL; также расшифрованные Base64/HEX→JSON,
  value-mapped и символьные модели): `GetStructuredRanges` (JSONL = несколько
  непересекающихся JSON-значений) → pretty-print → `GetCollapsibleRanges`:
  диапазоны по парам скобок/элементам, вложенные сосуществуют. Лимита хвоста
  и подстановок здесь нет.

Ключевые проверенные факты машинерии:

- `CollapsibleRegionsMachine` хранит диапазоны в `Dictionary<старт, длина>`:
  при одинаковом старте больший вытесняет меньший; свёрнутый старт пропускает
  `length - 1` строк (вложенные скрыты).
- Дефолт фолдинга — **всё свёрнуто** (`CreateDefaultSettings` →
  `CreateSettingsForAllCollapsed`, тест `DefaultSettingsCollapseJsonRegardlessOfSize`);
  `CollapseAll`/`ExpandAll`/`ResetAllToDefault` работают по всем диапазонам;
  хранится только состояние, отличное от дефолта, по `TextModel.UniqueId`.
- Следствие (решение пользователя): запись с **единственным** JSON/XML-фрагментом
  изначально свёрнута в одну строку-превью — пользователю сразу показывается
  много строк только в JSONL (каждое свёрнутое значение — одна видимая
  строка-превью) и в plain-записях. Поэтому лимит распространяется только на
  plain и JSONL; единственный фрагмент лимитом не трогается (раскрыл —
  хочет видеть всё).
- Свёрнутый диапазон рендерится через `GetCollapsedTextPreview` (проверяет
  `_substitutions` → «More lines», иначе превью до 8192 символов);
  копирование/поиск — через `GetCollapsedTextSubstitution` (тоже первым
  проверяет `_substitutions`) — подстановка маркера попала бы и в копию.
- `TextView` строит объекты строк только для видимых при текущем фолдинге
  строк — свёрнутый по умолчанию хвост снижает нагрузку.

Существующий канал настроек уже доезжает до каждой ячейки:
`ViewSettings` (`Settings:ViewSettings:` в `appsettings.yaml`) →
`TextOptions` (record struct: `BigLine`, `BigLineSize`) → `SettingsSnapshot` →
`SettingsMonitor.Update` → `DisplaySettingsMonitor` →
`LinePartViewModel.RefreshSettingsIfNeeded` пересоздаёт `TextModel`. Эталон
цепочки для нового поля — `BigLineSize`.

Итог брейншторма (ideator/skeptic/pragmatist, 3 раунда) с двумя решениями
пользователя: хвост JSONL — по границе значений; единственный JSON/XML-фрагмент
— без лимита. Принципиальных разногласий не осталось.

## Goals / Non-Goals

**Goals:**

- Настраиваемый порог (int ≥ 1, default 20), применяемый через существующий
  канал настроек без переоткрытия файлов и с горячей перезагрузкой.
- Порог действует на plain-записи (по исходным строкам, как сейчас) и на
  JSONL-записи (по видимым в свёрнутом виде строкам): высота строки по
  умолчанию ограничена порогом.
- Ни один путь (ошибка сохранения, `default(TextOptions)`, мусор в YAML,
  переполнение) не может дать поведение, отличное от текущего при дефолте.

**Non-Goals:**

- Ограничение записей с единственным JSON/XML-фрагментом (решение
  пользователя: свёрнут по умолчанию, разворачивает тот, кто хочет видеть
  всё; включая минифицированный JSON).
- Режим «не сворачивать» через значение 0 — отдельное изменение
  (`int.MaxValue` покрывает потребность).
- Порог на уровне отдельного формата лога; порог по числу значений
  (порог остаётся строчным).
- Перенос/миграция состояния раскрытия фолдинга при смене порога.
- Изменение форматирования фрагментов, структурного фолдинга, подписи.

## Decisions

1. **Поле `ViewSettings.CollapseToLines` (int, default 20), полное зеркало
   `BigLineSize`.** Точки: `TextOptions` (позиционный параметр),
   `TextOptions.FromSettings`/`Default`, `ApplicationSettings.UpdateDisplaySettings`,
   `BindSettings` (откат при ≤ 0 к предыдущему/дефолту), нормализация
   непарсируемого значения в `ProfileYamlConfigurationSource` (→ `"0"`),
   `SettingsViewModel` (Save-парс + `SetScalar("ViewSettings",
   "CollapseToLines", …)` + `Validate` + автофикс `FixCollapseToLines` → 20),
   `ViewSettingsViewModel.CollapseToLinesText`, `SettingsField.CollapseToLines`
   (= XAML `Tag` = switch фокуса), `SettingsWindow.xaml` (новая строка Grid
   после BigLineSize), бандл `LogGrokX/appsettings.yaml`, ключи
   `CollapseToLines` / `CollapseToLinesInvalid` / `FixCollapseToLines`
   в 8 resx. Альтернативы: «только YAML без UI» — настройка недоступна
   пользователю; «порог в `LogFormat`» — новый канал прокидки, больше правок.

2. **Позиционный параметр `TextOptions` с default 20 в конструкторе.**
   Существующие вызовы `new TextOptions(...)` и тесты не ломаются.

3. **Защитная нормализация в `TextModel`: эффективный порог =
   `CollapseToLines > 0 ? CollapseToLines : 20`** (одна константа). `TextOptions`
   — record struct: `default(TextOptions)` даёт 0, и пробел прокидки не может
   дать «More lines» на всю ячейку или выключенное сворачивание. По той же
   причине 0/отрицательное — ошибка валидации, а не семантика «выключить».

4. **Условие сворачивания без переполнения: `count - 1 > limit**
   (вместо `count > limit + 1`) + страховка `length > 0` перед созданием
   диапазона. Не переполняется при `int.MaxValue`.

5. **Plain-путь не меняется:** порог по исходным строкам, диапазон
   `(limit, textLines.Count - limit)`, подстановка «More lines: N»,
   копирование полного текста через `_plainSource`.

6. **JSONL-хвост в structured-ветке: по границе значений.** Если в записи
   несколько структурированных фрагментов (JSONL; многократно-фрагментные
   XML-записи — Допущение: включены по аналогии, тот же механизм), и строк,
   видимых в свёрнутом по умолчанию виде, больше `limit + 1`, создаётся
   хвостовой диапазон `(tailStart, count - tailStart)` с маркером
   «More lines: M». `tailStart` — начало первого фрагмента, чья видимая
   позиция ≥ limit: показанные значения не разрезаются, хвост покрывает
   всё до конца записи (включая хвостовой plain-текст). Видимая строка =
   строка свёрнутого по умолчанию вида: превью свёрнутого фрагмента — одна,
   обычная строка — одна (операционализация слов пользователя «изначально
   показывают много строк»; Допущение). Если после порога нет начала
   фрагмента — хвост не создаётся (принимается). Альтернатива «порог по
   форматированным строкам» отвергнута: при дефолтном сворачивании счётчик
   не соответствовал бы видимому; «порог по числу значений» — другой смысл
   настройки.

7. **Единственный фрагмент — без хвоста (решение пользователя).** Записи с
   одним JSON/XML-фрагментом (и смешанные plain + единственный фрагмент,
   которые сегодня тоже не ограничены) не получают хвост: их отображение от
   порога не зависит. Это же снимает риски пересечения хвоста со
   структурными диапазонами и разрезания структуры: хвост начинается только
   на границе фрагмента, вложенные диапазоны скрытых значений целиком внутри
   хвоста.

8. **Коллизия same-start на границе хвоста принимается.** Фрагмент на
   `tailStart` имеет внешний диапазон с тем же стартом; правило
   Dictionary «больший вытесняет меньший» оставляет хвост — внешний фолдинг
   этого значения теряется (внутренние сохраняются). Значение скрыто хвостом;
   после разворачивания хвоста показывается без внешнего фолдинга.
   Косметическая потеря, покрывается тестом.

9. **Маркер «More lines: M» — только для превью.** Подстановка маркера
   применяется при рендере свёрнутого хвоста (`GetCollapsedTextPreview`);
   копирование и поиск получают полный текст скрытых строк по существующим
   правилам structured-пути (инлайн-текст диапазона), а не маркер.
   Реализация: хвостовые подстановки хранятся отдельно от `_substitutions`
   (или старты хвоста отслеживаются в `TextModel`), `GetCollapsedTextSubstitution`
   их не возвращает. Без этого копия свёрнутой JSONL-записи содержала бы
   «More lines: M».

10. **Дефолт «всё свёрнуто» достаётся бесплатно.** Хвост — обычный диапазон в
    `CollapsibleRanges`, поэтому дефолтный фолдинг сворачивает его вместе с
    остальными; `CollapseAll`/`ExpandAll`/`ResetAllToDefault` и общее
    состояние фолдинга по `UniqueId` работают без правок
    `CollapsibleRegionsMachine`. `TextView` при смене порога удаляет старую
    запись из `TextViewSharedFoldingState`, поэтому состояние не возвращается
    и при смене порога обратно.

11. **Состояние фолдинга при смене порога не переносится (risk-accept).**
    Запись фолдинга привязана к номеру строки; смена порога сдвигает
    `tailStart` — запись отображается свёрнутой по новому порогу, а старое
    состояние для прежнего порога удаляется.

12. **UI: новая строка Grid на вкладке View после `BigLineSize`** со сдвигом
    последующих строк; фокус на бокс по `SettingsField.CollapseToLines`.

## Risks / Trade-offs

- [Молчаливая неполнота прокидки: забыто поле в одном слое] → зеркало
  `BigLineSize` как чек-лист (grep соседей `CollapseToLines`) + тесты
  `FromSettings`, YAML roundtrip, применение при старте и hot reload.
- [`default(TextOptions)` = 0] → нормализация в `TextModel` (решение 3) +
  тест `default(TextOptions)` → сворачивание по 20.
- [Переполнение `limit + 1` при `int.MaxValue`] → вычитание и страховка
  `length > 0` (решение 4) + тест на `int.MaxValue`.
- [Счётчик видимых строк не совпадает с ожиданиями пользователя
  (превью значения = одна строка)] → Допущение зафиксировано в spec и
  design; сценарий-тест; при необходимости скорректировать после ревью.
- [Копия/поиск свёрнутого JSONL-хвоста возвращают маркер «More lines»] →
  подстановка только для превью (решение 9) + тест копирования и поиска.
- [Внешний фолдинг значения на границе хвоста вытесняется] → принимается
  (решение 8) + тест same-start.
- [Существующие JSONL/structured-тесты меняют ожидания] → прогон тестов с
  дефолтом 20 до миграции; фикстуры с >21 видимой строкой — явный порог в
  опциях теста или короче фикстура.
- [Совпадения поиска внутри свёрнутого хвоста не подсвечиваются, пока хвост
  не развёрнут] → поведение как у plain-хвоста; проверить вручную и тестом
  (см. Open Questions).
- [Regресс производительности фолдинга (#38)] → хвост не меняет механизм
  кэширования `GlyphLine` по строкам; экономия на невидимых строках; ночное
  сравнение `StructuredTextBenchmark`.
- [Потеря раскрытия при смене порога] → принимается (решение 11); сценарий
  «свёрнуто, без ошибки» в spec.
- [Большие пороги: высота строки] → спайк-замер (запись 50 000 строк,
  порог 50 000); при неприемлемой высоте — принять.
- [Сдвиг Grid-строк в `SettingsWindow.xaml`] → ручная проверка всех полей
  вкладки после сдвига.
- [Забытые переводы в 7 локализованных resx] → `LocalizationTests`.

## Migration Plan

- Для существующих установок без ключа в YAML действует default 20. Для plain
  и записей с единственным фрагментом поведение не меняется; JSONL-записи
  длиннее порога получают свёрнутый хвост значений — запрошенное изменение,
  отмечено в proposal. Ключ с комментарием добавляется в бандл
  `LogGrokX/appsettings.yaml`.
- Откат: инкремент «ядро plain» нейтрален при пороге 20 и откатывается
  отдельно; инкремент «JSONL-хвост» — отдельный коммит/точка отката;
  полный откат — реверт, невалидный ключ в пользовательском YAML безвреден.

## Open Questions

- Точная видимость подсветки совпадений поиска внутри свёрнутого JSONL-хвоста
  (проекция `StructuredSourceMap`): по умолчанию — как у plain-хвоста; не
  меняет подход; проверить при реализации.
- Результат спайк-замера больших порогов (высота/прокрутка при 50 000 строк):
  принять или вынести оптимизацию отдельно — не блокирует задачу.
- Режим «не сворачивать» (явная семантика вместо `int.MaxValue`): возможное
  отдельное изменение.

## Verification results

Spike (50 000-line records, `ViewSettings.ViewBigLine = Break`, `BigLineSize = 9728`, threshold 50 000, Release):

- plain: `TextModel` build 81 ms, `Count = 50 000`, no tail; `TextView` measure/arrange 1.88 s, desired height 563 086 DIP, 133 MB allocated.
- single JSON array (`[...50 000 numbers...]`): build 33 ms, `Count = 50 002`, only structural ranges, no tail; layout 0.33 s, desired height 563 108 DIP, 103 MB.
- JSONL (50 000 values): build 266 ms, `Count = 150 000`, 50 000 structural ranges, no tail at threshold 50 000; layout 0.93 s, desired height 1 689 258 DIP.

Accepted limitation: with a very large threshold a single grid cell can become hundreds of thousands of DIP tall and its first layout takes ~1–2 s; this is inherent to showing that many lines in one record and is acceptable for the opt-in extreme case (`int.MaxValue` means never collapse). Default 20 keeps rows bounded.

`StructuredTextBenchmark` (`ShortRun`, same machine, baseline `HEAD` vs change): allocations are identical within noise (e.g. `CreateTextModel` ItemCount=5000: 11 971 172 B vs 11 972 069 B); means are dominated by short-run noise (17.0 ms vs 22.8 ms for ItemCount=5000, 298 µs vs 276 µs for ItemCount=100). No regression observed: for a single fragment `AddStructuredTail` is skipped, and its only change on that path is one branch plus `UniqueId` normalization.

Manual/automated scenario check:
- threshold change reaches an already-open `LinePartViewModel` and rebuilds its `TextModel` (`LiveSettingsRefreshTests.PartFollowsCollapseToLinesChangesWithoutReopening`); settings save/hot reload and invalid-value fallback are covered by `ProfileSettingsTests`, `YamlSettingsFileTests`, `SettingsMonitorTests`;
- JSONL tail/default folding/collapse-all/expand-all/reset-all are covered by `FoldingStateSharingTests` and `TextModelTests`; single JSON/XML independence by `TextModelTests`/`DecodedValuesTests`;
- copy of collapsed tail contains hidden text without `More lines` for plain, JSONL and value-mapped cells (`TextModelTests`, `ValueMappingTests`);
- collapsed JSONL tail shows the marker line; `TryGetOriginalText` / `GetOriginalHighlightRanges` do not map marker offsets to hidden text (same observable search behavior as a plain tail: matches in the hidden tail are highlighted after expansion), while expanded hidden lines map original text and highlights (`TextModelTests.JsonlCollapsedTailAndExpandedHiddenLinesDontMapMarkerToHiddenText`);
- decoded Base64/HEX JSONL gets the tail after BIN toggle (`DecodedValuesTests`); View tab rows 0–14 are sequential after the Grid shift and focus navigation is covered by `WindowTests`.
