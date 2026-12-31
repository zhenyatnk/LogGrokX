# Tasks

## 1. Ядро: TextOptions и plain-путь TextModel

- [x] 1.1 Добавить в `TextOptions` (`LogGrokX/SettingsMonitor.cs`) позиционный
  параметр `CollapseToLines` с default 20; обновить `TextOptions.Default` и
  `FromSettings`; убедиться, что `dotnet build LogGrokX.sln` проходит
  (компилятор находит все явные `new TextOptions(...)`), а `dotnet test
  --filter TextModelTests` остаётся зелёным (default 20 = прежнее поведение)
- [x] 1.2 В `TextModel` (`LogGrokX/TextModel.cs`) в plain-ветке заменить
  константу `CollapseToLines` на значение из `TextOptions` с нормализацией
  неположительных к 20, условием `sourceLineCount - 1 > limit` (без
  переполнения) и страховкой `length > 0`; добавить тесты в `TextModelTests`:
  порог 5 (диапазон `(5, …)` и подпись «More lines»), ровно N+1 исходных
  строк (без сворачивания), порог `int.MaxValue` (без сворачивания и
  переполнения), `default(TextOptions)` (свёртка по 20), запись с переносом
  строк при `BigLine = Break` (порог по исходным строкам, показ по
  визуальным); проверить `dotnet test --filter TextModelTests`

## 2. Ядро: JSONL-хвост в structured-пути

- [x] 2.1 В structured-ветке `TextModel` (после `GetStructuredProperties`)
  добавить хвостовой диапазон только для записей с несколькими
  структурированными фрагментами: если строк, видимых в свёрнутом по
  умолчанию виде (превью свёрнутого фрагмента — одна, обычная строка —
  одна), больше `limit + 1`, — диапазон `(tailStart, count - tailStart)`,
  где `tailStart` — начало первого фрагмента с видимой позицией ≥ limit
  (показанные значения не режутся, хвост покрывает всё до конца записи);
  после порога нет начала фрагмента — хвоста нет; длина ≥ 2; записи с
  единственным фрагментом (включая минифицированный JSON и смешанные
  plain + единственный фрагмент) хвоста не получают; подстановка маркера
  «More lines: M» применяется только к превью свёрнутого хвоста; проверить
  `dotnet build` и добавить тесты в `TextModelTests`: JSONL из многих
  значений (хвост с границы значения, показано ровно ~N видимых строк),
  порог на видимой строке внутри набора значений (граница — следующее
  значение), ровно N+1 видимая строка (без хвоста), единственный большой и
  минифицированный JSON (хвоста нет, разворачивается полностью), XML с
  одним фрагментом (хвоста нет), same-start (внешний диапазон граничного
  значения вытеснен, внутренние работают)
- [x] 2.2 Обеспечить полное копирование/поиск свёрнутого хвоста: копия
  JSONL-записи со свёрнутым хвостом содержит скрытые значения по правилам
  копирования свёрнутых диапазонов, маркер «More lines» в результат не
  попадает; добавить тесты копирования (JSONL и plain) и дефолтного
  состояния (хвост свёрнут вместе с остальными диапазонами, `CollapseAll`/
  `ExpandAll`/`ResetAllToDefault` включают хвост — расширить
  `FoldingStateSharingTests`); прогнать `dotnet test --filter
  "TextModelTests|FoldingStateSharingTests|DecodedValuesTests"` и
  мигрировать существующие фикстуры JSONL/structured длиннее 21 видимой
  строки (явный порог в опциях теста или короче фикстура)
- [x] 2.3 Проверить расшифрованные модели: Base64/HEX → JSONL длиннее порога
  получает хвост после переключения BIN без re-toggle; расшифрованный
  единственный JSON хвоста не получает; добавить тест в `DecodedValuesTests`
  и проверить `dotnet test --filter DecodedValuesTests`

## 3. Настройки и YAML

- [x] 3.1 Добавить `ViewSettings.CollapseToLines` (int, default 20) в
  `LogGrokX/ViewSettings.cs` и копирование поля в
  `ApplicationSettings.UpdateDisplaySettings`; добавить ключ с комментарием в
  бандл `LogGrokX/appsettings.yaml` (`ViewSettings: CollapseToLines: 20`);
  проверить `dotnet build LogGrokX.sln`
- [x] 3.2 Добавить откат невалидного значения (≤ 0 → предыдущее/дефолт) в
  `ApplicationSettings.BindSettings` и нормализацию непарсируемого значения
  в "0" в `ProfileYamlConfigurationSource` (зеркало `BigLineSize`); расширить
  `ProfileSettingsTests` и `YamlSettingsFileTests` сценариями
  загрузки/roundtrip нового ключа (валидное, невалидное, мусорное значения)
  и проверить `dotnet test --filter ProfileSettingsTests+YamlSettingsFileTests`
- [x] 3.3 Добавить в `SettingsMonitorTests` проверку, что изменение только
  `CollapseToLines` публикует новый `SettingsSnapshot` (новая версия
  `TextOptions`); проверить `dotnet test --filter SettingsMonitorTests`

## 4. Окно настроек: поле и валидация

- [x] 4.1 Добавить `ViewSettingsViewModel.CollapseToLinesText` (инвариантная
  культура), `SettingsField.CollapseToLines` в `SettingsProblem.cs`,
  парсинг и `SetScalar("ViewSettings", "CollapseToLines", …)` в
  `SettingsViewModel.Save`, проблему валидации `CollapseToLinesInvalid`
  (0, отрицательное, непарсируемое) в `Validate` и автофикс
  `FixCollapseToLines` (сброс к 20) в `SettingsViewModel.AutoFix.cs`;
  расширить `SettingsAutoFixTests` зеркальными сценариями BigLineSize
  (ошибка, автофикс, навигация) и проверить `dotnet test --filter
  SettingsAutoFixTests`
- [x] 4.2 Добавить строку в Grid вкладки View в `SettingsWindow.xaml` после
  `BigLineSize` (со сдвигом последующих строк), бокс и кейс фокуса в
  `SettingsWindow.xaml.cs` (`SettingsField.CollapseToLines`); расширить
  `WindowTests` проверкой фокуса на новом боксе и проверить `dotnet test
  --filter WindowTests`; вручную убедиться, что все поля вкладки View
  остались на месте после сдвига Grid

## 5. Локализация

- [x] 5.1 Добавить ключи `CollapseToLines`, `CollapseToLinesInvalid`,
  `FixCollapseToLines` в `Localization/Strings.resx` и во все 7 локализованных
  resx (de, es, fr, ja, pl, pt-BR, ru); проверить `dotnet test --filter
  LocalizationTests` (полнота ключей)

## 6. Интеграция и итоговая верификация

- [x] 6.1 Прогнать `dotnet build LogGrokX.sln -t:Rebuild` и
  `dotnet test LogGrokX.sln`: 0 warnings, 0 errors, все тесты зелёные
- [x] 6.2 Ручная проверка сценариев spec: смена порога (например 5) в окне
  настроек перестраивает сворачивание без переоткрытия (plain и JSONL);
  правка `appsettings.yaml` на диске применяется горячей перезагрузкой,
  мусорное значение откатывается к 20; JSONL-лог — значения за порогом
  скрыты целиком, CollapseAll/ExpandAll/ResetAllToDefault включают хвост;
  JSON-лог с единственным фрагментом — отображение не зависит от порога,
  разворачивается полностью; копия свёрнутой ячейки (plain и JSONL)
  содержит весь текст; поиск по свёрнутому хвосту не ломает навигацию
  (поведение — как у plain-хвоста, зафиксировать наблюдение); раскрытая
  запись после смены порога отображается свёрнутой без ошибок; decoded
  (BIN) JSONL-ячейка показывает хвост
- [x] 6.3 Спайк-замер больших порогов: запись ~50 000 строк при пороге
  50 000 (plain и JSON) — высота строки и прокрутка приемлемы; сравнить
  `StructuredTextBenchmark` с базой (ночное сравнение) на отсутствие
  регресса; иначе зафиксировать результат в design как принятое ограничение

## Workflow follow-up

- Ревью изменения и архивация (`openspec archive`) после приёмки.
- Синхронизация главных specs выполняется при архивации.
