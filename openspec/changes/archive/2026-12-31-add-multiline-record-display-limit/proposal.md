# Proposal

## Why

Порог отображения многострочных записей захардкожен: запись из более чем 21 строки
сворачивается после 20-й строки (`TextModel.CollapseToLines = 20`), и пользователь не
может это изменить — приходится вручную разворачивать каждую длинную запись (или мириться
с лишней высотой строк при маленьком желаемом пороге). Кроме того, лимит действует только
на обычный текст: JSONL-записи из многих значений изначально показывают по строке на
каждое свёрнутое значение и никак не ограничены по высоте.

## What Changes

- Новая настройка `ViewSettings.CollapseToLines` (int, default 20) — сколько строк записи
  показывается до сворачивания хвоста; YAML-ключ `Settings:ViewSettings:CollapseToLines`.
- Значение прокидывается существующим каналом настроек (`TextOptions` →
  `SettingsSnapshot` → `SettingsMonitor` → `DisplaySettingsMonitor` → `TextModel`) и
  применяется без переоткрытия файлов, включая горячую перезагрузку `appsettings.yaml`.
- Поле на вкладке View окна настроек (рядом с настройками «большой строки»), с валидацией
  (0 и отрицательные — ошибка), автофиксом к 20 и локализацией во всех 8 resx.
- Лимит применяется к plain-записям (порог по исходным строкам, как сейчас) и к
  JSONL-записям из нескольких JSON-значений (порог по строкам, видимым в свёрнутом
  по умолчанию виде): значения за пределами порога скрываются целиком за маркером
  «More lines: M» с границы значения. Записи с единственным JSON/XML-фрагментом
  лимитом не затрагиваются: они свёрнуты по умолчанию, а разворачивает их пользователь,
  который хочет видеть фрагмент целиком (решение пользователя).
- Защитная нормализация в `TextModel`: неположительное значение трактуется как 20;
  условие сворачивания переписано без переполнения, поэтому `int.MaxValue` допустимо и
  означает «никогда не сворачивать».
- Остальное поведение сохраняется: механика сворачивания и разворота, подпись
  «More lines: N», копирование полного текста, структурный фолдинг видимой части,
  индексная колонка.

## Capabilities

### New Capabilities

- `multiline-record-display`: отображение многострочных записей — настраиваемый порог
  сворачивания хвоста записи (обычный текст и JSONL), его применение и восстановление
  при невалидных значениях.

### Modified Capabilities

(нет — главных спецификаций в проекте пока нет, `openspec list --specs` пуст)

## Impact

- Код (LogGrokX): `TextModel.cs` (plain-ветка + JSONL-хвост в structured-ветке,
  включая подстановку маркера и полнотекстовое копирование хвоста),
  `SettingsMonitor.cs`, `ViewSettings.cs`,
  `ApplicationSettings.cs`, `Settings/SettingsViewModel.cs` (+ `.AutoFix.cs`),
  `Settings/ViewSettingsViewModel.cs`, `Settings/SettingsProblem.cs`,
  `Settings/SettingsWindow.xaml` (+ `.xaml.cs`),
  `Settings/ProfileYamlConfigurationSource.cs`, бандл `appsettings.yaml`
  (копируется как `appsettings.defaults.yaml`), `Localization/Strings*.resx` ×8.
  `CollapsibleRegionsMachine` правок не требует: хвост — обычный collapsible-диапазон,
  дефолт «всё свёрнуто» сворачивает его автоматически. `TextView` и
  `TextViewSharedFoldingState` сбрасывают сохранённое состояние раскрытия при смене
  порога, чтобы старое состояние не возвращалось при обратной смене значения.
- Тесты (LogGrokX.Tests): `TextModelTests` (plain и JSONL-кейсы), `FoldingStateSharingTests`,
  `DecodedValuesTests`, `SettingsAutoFixTests`, `WindowTests`, `SettingsMonitorTests`,
  `ProfileSettingsTests`, `YamlSettingsFileTests`, `LocalizationTests`.
- Поведение по умолчанию для обычного текста не меняется (default 20); отображение
  JSONL-записей длиннее порога меняется осознанно (хвост значений сворачивается) —
  это запрошенное расширение; записи с единственным JSON/XML-фрагментом не меняются.
