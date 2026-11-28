# KeyER — устройство приложения (1.3.0)

## Технологии

- Windows 10/11, C#, .NET 8, WinForms PerMonitorV2.
- Win32 RegisterHotKey, SendInput и GetGUIThreadInfo.
- JSON-профили в %LOCALAPPDATA%\KeyER\settings.json (схема 5).
- Локальный именованный канал для VS Code; DTE для Visual Studio.
- Нет обязательного сетевого сервиса, сбора пользовательских нажатий или облачного API.

## Слои

| Подсистема | Файлы |
|---|---|
| UI и документы | MainForm, MainForm.DocumentUX, SettingsForm, VisualTheme, SyntaxPainter, EditorStatistics, WindowGeometry |
| Жизненный цикл | SessionLifecycle, SessionLease |
| Устройство ввода | TypingEngine, ITypingDevice, WindowsTypingDevice, Native, TargetCompatibility |
| Text | HumanTextEngine, HumanReview, UnicodeElements |
| Code | CodeAnalyzer, CodeTypingEngine |
| Humanizer | TypingPlan, HumanizerPlanner, HumanMotorModel, HumanBehaviorModel, KeyboardLayouts |
| Симуляция | PlanSimulator, MainForm.PlanPreview |
| Интеграции | IdeBridgeServer, VisualStudioDteSession, extensions/vscode |
| Сохранность | Model/SettingsStore, AtomicDocumentWriter, SingleInstanceGuard, HotkeyRegistrationCoordinator |
| Диагностика | DiagnosticLog, TypingSessionReport, BetaSupportReport |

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

Проверяемый Code — опциональный режим, только для пустого документа.
VS Code Extension 1.2.1 и 1.3.0 работают с каналом KeyER.IdeBridge.v2,
ограниченным текущим пользователем Windows. Подготовка и сверка
используют sessionId; inspect не меняет документ, complete проверяет
версию документа перед разрешённой правкой. DTE проверяет идентичность
документа Visual Studio и содержимое перед правкой; COM-вызовы выполняются
на STA-потоках. Операция, уже принятая IDE, не является обратимой автоматически.

## Приватность и данные

SettingsStore атомарно сохраняет настройки и резервную копию. Исходник
сохраняется на диск только вручную. В журнал и отчёт не записываются
исходный текст, заголовки чужих окон или пути документов. Локальный
отчёт отдельно показывает число обработанных UTF-16 единиц и результат
проверки IDE. Внешняя отправка отчёта производится самим пользователем.

Руководства: [стабилизация 1.2.1](STABILITY_1.2.1.md),
[Humanizer 3.0](HUMANIZER_3.md), [проверки](TESTING.md),
[дорожная карта](../ROADMAP.md).
