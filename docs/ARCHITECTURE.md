# KeyER — устройство приложения (1.5.0)

## Технологии

- Windows 10/11, C#, .NET 8, WinForms PerMonitorV2.
- Win32 RegisterHotKey, SendInput и GetGUIThreadInfo.
- JSON-профили в %LOCALAPPDATA%\KeyER\settings.json (схема 5).
- Локальный именованный канал для VS Code; DTE для Visual Studio.
- Нет обязательного сетевого сервиса, сбора пользовательских нажатий или облачного API.

## Слои

| Подсистема | Файлы |
|---|---|
| UI и документы | MainForm, MainForm.DocumentUX, MainForm.Tabs, MainForm.Search, SnippetSearch, SettingsForm, VisualTheme, SyntaxPainter, EditorStatistics, WindowGeometry |
| Жизненный цикл | SessionLifecycle, SessionLease |
| Устройство ввода | TypingEngine, ITypingDevice, WindowsTypingDevice, Native, TargetCompatibility |
| Text | HumanTextEngine, HumanReview, UnicodeElements |
| Code | CodeAnalyzer, CodeLexicalScanner, CodeKeywords, CodeTypingEngine |
| Humanizer | TypingPlan, HumanizerPlanner, HumanMotorModel, HumanBehaviorModel, KeyboardLayouts |
| Симуляция | PlanSimulator, MainForm.PlanPreview |
| Интеграции | IdeBridgeServer, VisualStudioDteSession, extensions/vscode |
| Сохранность | Model/SettingsStore, AtomicDocumentWriter, SourceFileCodec, SingleInstanceGuard, HotkeyRegistrationCoordinator |
| Диагностика | DiagnosticLog, TypingSessionReport, BetaSupportReport |

## Редактор

Каждый DocumentTab владеет своим RichTextBox и SyntaxPainter, метаданными
файла и режимом. При переключении MainForm меняет активные ссылки, не
копируя текст и не сбрасывая нативное выделение и историю отмены.
Во время сессии переключение и редактирование заблокированы.
Поиск кешируется по ревизии документа и параметрам. SourceFileCodec
распознаёт BOM, сохраняет формат и вычисляет контрольную сумму файла;
AtomicDocumentWriter проверяет её непосредственно перед заменой.
Вкладки живут в памяти только до закрытия приложения.

## Жизненный цикл

Idle → Countdown/Preflight → Typing ↔ Paused → Verifying → Idle.
Диагностика занимает отдельное состояние CheckingTarget. Stop переводит
активную операцию в Stopping; слот освобождается только после очистки.
Каждая попытка получает собственный ID и связанный токен отмены.
Входные текст, режим, профиль, язык и файл фиксируются перед подготовкой IDE.
События движка проверяются по ID актуальной попытки.

При старте фиксируется Win32-идентичность цели и её фокусного контрола.
Перед каждой партией событий движок проверяет отмену, паузу, фокус и
модификаторы. Проверка не считывает содержимое стороннего поля; смена
логического поля в рамках одного HWND может остаться незамеченной.
Прерывание не откатывает уже отправленные события.

## Планирование и Unicode

Text и Code используют общий план типизированных действий, моторную модель
и модель поведения. План хранит снимок настроек и исходника, вычисляется
потоково и не обращается к Windows. TypingEngine исполняет действия
с прежними защитами; PlanSimulator использует тот же поток в виртуальном
буфере и рассчитывает длительность. Формат и seed описаны в
[Humanizer 4.0](HUMANIZER_4.md).
Text выполняет локальные поправки в безопасных сегментах.
Code строит лексический план, не меняющий исходник, и использует
контекстные задержки. Строки со сложными графемами выводятся без
навигационных правок. Графемный пакет Windows отправляется одним вызовом;
отдельные пакеты повторно проверяют цель. Неполные UTF-16 последовательности
отклоняются. Для тестирования используются ITypingDevice и BufferDevice.

## Интеграции IDE

Проверяемый Code — опциональный режим, по умолчанию пустой документ.
VS Code 1.4.0 и 1.5.0 используют канал KeyER.IdeBridge.v3 (CurrentUserOnly).
Расширение range-session отслеживает вставку, защищает префикс/суффикс,
версию и хеш исходника. inspect читает; complete требует идентификатор
сверки и ту же версию и вносит только минимальную разрешённую правку.
DTE читает пустой документ Visual Studio на STA-потоках без записи:
COM не гарантирует атомарное условие версии. Операция, уже принятая IDE,
автоматически не откатывается. См. [Code Intelligence 2.0](CODE_INTELLIGENCE_2.md).

## Приватность и данные

SettingsStore атомарно сохраняет настройки и резервную копию. Исходник
сохраняется на диск только вручную. В журнал и отчёт не записываются
исходный текст, заголовки чужих окон или пути документов. Локальный
отчёт отдельно показывает число обработанных UTF-16 единиц и результат
проверки IDE. Внешняя отправка отчёта производится самим пользователем.

Руководства: [стабилизация 1.2.1](STABILITY_1.2.1.md),
[Humanizer 3.0](HUMANIZER_3.md), [проверки](TESTING.md),
[дорожная карта](../ROADMAP.md).
