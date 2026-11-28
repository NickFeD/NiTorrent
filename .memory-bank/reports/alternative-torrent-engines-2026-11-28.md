# Второй торрент-движок NiTorrent: подготовка реализации

Дата: 2026-11-28. Статус: исследование исходников и официальной документации; интеграции и измерений нет.
Продолжает [предварительное сравнение 26 ноября](../../docs/analysis/ENGINE_CANDIDATES_2026-11-26.md).
Рекомендации ниже не означают, что пользователь выбрал конкретный движок.

Последующее согласование: владелец выбрал направление встроенного libtorrent и хочет начать
с x64 PoC в другом чате. См. [передачу работы](../notes/libtorrent-implementation-handoff-2026-11-28.md)
и AGR-002. Ниже сохранено исходное исследование до этого согласования.

## Требования владельца

- Предпочтителен движок внутри NiTorrent.
- Допускается отдельный фоновый процесс, который не работает без основного приложения.
- Не устанавливать движок как службу Windows.
- Ранее согласовано: один активный движок; смена после перезапуска, без распределения торрентов между движками ([требования](../../docs/analysis/MODULAR_MONOLITH_REQUIREMENTS.md), строка 38).
- Уход основного приложения в трей не равен завершению процесса. Политику закрытия окна сохранять отдельно от остановки приложения.

## Предварительная рекомендация

Первым проверить **libtorrent (Rasterbar)**: встраиваемая C++-библиотека подходит предпочтению владельца.
Рекомендованный для проверки путь: отдельный адаптер Torrents, небольшой нативный мост с C ABI и вызовы из .NET.
Это предложение по реализации; готовая пригодная .NET-обёртка пока не выбрана и не проверена.
Вместо DLL можно исследовать собственный дочерний host с тем же libtorrent для изоляции нативного сбоя.
Такой host — часть NiTorrent, а не отдельная установленная служба; придётся определить свой IPC.
Основание: [описание библиотеки](https://www.libtorrent.org/), [сборка, включая Windows](https://www.libtorrent.org/building.html).

Запасной вариант — **Transmission как приватный дочерний backend** с отдельным профилем.
Он позволяет использовать документированный RPC вместо собственного нативного моста.
Поставка конкретного Windows executable, режим без UI, профиль, preview и аварийная остановка требуют PoC.
Наличие Windows MSI само по себе не подтверждает, что нужный daemon входит в выбранную поставку.
Источники: [Windows download](https://transmissionbt.com/download.html), [RPC 4.1.3](https://github.com/transmission/transmission/blob/4.1.3/docs/rpc-spec.md).

## Сравнение кандидатов

| Кандидат | Интеграция | Что подтверждено документацией | Оценка для текущей задачи |
| --- | --- | --- | --- |
| libtorrent Rasterbar | Встроенная библиотека или собственный host | Session, alerts, file priorities, peers, resume data | Первый кандидат: соответствует предпочтению встраивания; основная работа — мост, lifecycle и поставка |
| Transmission | Управляемый дочерний процесс + RPC | Добавление, выбранные файлы, состояния/пиры, удаление с данными и без | Запасной кандидат; нужно подтвердить Windows-поставку и preview без принятия в коллекцию |
| qBittorrent | Отдельный клиент + WebUI HTTP | Содержимое, приоритеты, трекеры, sync общей информации и пиров | Полезен для готового backend, но сейчас не приоритет: требуется доказать приватный запуск/остановку на Windows |
| aria2 | Дочерний aria2c + JSON-RPC | Magnet metadata-only, выбор файлов, статусы, getPeers; также другие протоколы | Кандидат, если нужен универсальный загрузчик; паритет торрент-сценариев и удаление данных требуют отдельной проверки |

Документация: [libtorrent torrent_handle](https://www.libtorrent.org/reference-Torrent_Handle.html),
[libtorrent session](https://www.libtorrent.org/reference-Session.html),
[qBittorrent WebUI 5.0+](https://github.com/qbittorrent/qBittorrent/wiki/WebUI-API-%28qBittorrent-5.0%29),
[aria2 RPC и параметры](https://aria2.github.io/manual/en/html/aria2c.html).
qBittorrent использует libtorrent; HTTP-интерфейс готового клиента и встраивание самой библиотеки — разные варианты интеграции ([официальный INSTALL](https://github.com/qbittorrent/qBittorrent/blob/master/INSTALL)).
Ни один кандидат пока не доказал выигрыш скорости, RAM или CPU на нагрузке NiTorrent.

## Что уже подготовлено в коде

Адаптер реализует пять интерфейсов; пример регистрации — `src/Modules/Torrents/Engines/MonoTorrent/DependencyInjection.cs:11`.

| Интерфейс | Обязательное поведение |
| --- | --- |
| `ITorrentEngineLifecycle` | Start, закрыть приём работы, Stop, Dispose; `src/Modules/Torrents/Application/Torrents/Abstract/ITorrentEngineLifecycle.cs:3` |
| `ITorrentRuntimeGateway` | Add/Exists/Start/Pause, выбор файлов, Remove(deleteFiles); `src/Modules/Torrents/Application/Torrents/Abstract/ITorrentRuntimeGateway.cs:5` |
| `ITorrentMetadataProvider` | Извлечь metadata до подтверждённого добавления; `src/Modules/Torrents/Application/Torrents/Abstract/ITorrentMetadataProvider.cs:5` |
| `ITorrentRuntimeStatusProvider` | Get/GetAll со стабильным Guid, состоянием, ошибкой, скоростями/прогрессом; `src/Modules/Torrents/Application/Torrents/Abstract/ITorrentRuntimeStatusProvider.cs:5` |
| `IEngineSettingsService` | Initialize/ApplySettings; `src/Modules/Torrents/Application/Settings/IEngineSettingsService.cs:3` |

`ITorrentPeersProvider`, `ITorrentTrackersProvider` и `ITorrentSummaryProvider` — дополнительные возможности.
Сборщик проверяет их на том же объекте status provider; отдельной регистрации peers недостаточно (`src/Modules/Torrents/Infrastructure/Torrents/InMemoryTorrentRuntimeStateSource.cs:76`, `:130`, `:159`).
В конце исследования в изменяемом рабочем дереве уже обнаружен `ITorrentTrackersProvider`
(`src/Modules/Torrents/Application/Torrents/Abstract/ITorrentTrackersProvider.cs`), реализованный status provider MonoTorrent.
Перед фиксацией паритета повторно проверить peers/trackers и остальные возможности: исходники меняются параллельно.
UI использует Contracts; типы новой библиотеки должны остаться внутри адаптера.

## Что необходимо решить перед полноценной реализацией

1. **Подготовка без старта передачи.** Session вызывает Add → перечитывает намерение → выбор файлов → Start/Pause. Новый Add должен соблюдать этот порядок (`src/Modules/Torrents/Application/Torrents/TorrentSession.cs:267`).
2. **Предпросмотр magnet.** Получить metadata, показать файлы и отменить операцию без принятия в пользовательскую коллекцию. Текущий MonoTorrent возвращает TorrentBytes; Create повторно извлекает metadata и сохраняет Source (`src/Modules/Torrents/Engines/MonoTorrent/TorrentMetadataProvider.cs:43`, `src/Modules/Torrents/Application/Torrents/UseCase/CreateTorrentDownloadUseCase.cs:18`). Временное добавление через RPC требует cleanup, изоляции и проверки отсутствия передачи содержимого до подтверждения.
3. **Идентификаторы.** Сохранить NiTorrent Guid и построить отображение в native handle/hash/backend id. Нормализовать v1/v2/hybrid: сейчас InfoHash — одна строка, stable key предпочитает v1 (`src/Modules/Torrents/Application/Torrents/DTo/TorrentMetadata.cs:6`, `src/Modules/Torrents/Engines/MonoTorrent/TorrentStableKeyAccessor.cs:15`).
4. **Выбор файлов.** Сейчас сохранён FullPath, а не backend file index. Проверить корневую папку, Unicode, разделители, pad files и отображение в native indices (`src/Modules/Torrents/Contracts/Models/TorrentFileEntry.cs:3`, `src/Modules/Torrents/Engines/MonoTorrent/TorrentRuntimeGateway.cs:42`). Для libtorrent приоритеты до получения metadata не применяются; порядок необходимо проверить ([torrent_handle](https://www.libtorrent.org/reference-Torrent_Handle.html)).
5. **Данные и переключение.** Каталог, источники, выбор и намерения принадлежат NiTorrent; resume/cache — адаптеру. Развести каталоги движков, определить recheck существующих файлов. Совместимость fast-resume между движками не заявлять (`src/Modules/Torrents/Infrastructure/Torrents/JsonTorrentRepository.cs:194`, `src/Modules/Torrents/Engines/MonoTorrent/EngineSettingsService.cs:45`).
6. **Настройки.** Отделить общие ограничения от MonoTorrent-параметров: disk rates, FastResumeMode BestEffort/Accurate, autosave metadata. Неподдерживаемую настройку показывать недоступной; не молча игнорировать (`src/Modules/Torrents/Contracts/Settings/TorrentEngineSettings.cs`, `src/Modules/Torrents/Engines/MonoTorrent/EngineSettingsService.cs:48`).
7. **Статусы.** Зафиксировать единицы скоростей/лимитов, шкалу и смысл прогресса выбранных файлов, состояния подготовки/паузы/ошибки. Connected seeds и swarm seeds — разные величины (`src/Modules/Torrents/Engines/MonoTorrent/TorrentRuntimeStatusProvider.cs`, `src/Modules/Torrents/Contracts/Torrents/DTo/TorrentRuntimeStatus.cs`).
8. **Регистрация и выбор.** Выбор движка хранить до старта host; зарегистрировать ровно один набор интерфейсов. Сейчас MonoTorrent указан явно, selector отсутствует (`src/NiTorrent.App/App.xaml.cs:67`, `src/NiTorrent.App/NiTorrent.App.csproj:101`, `src/Modules/Torrents/Contracts/Settings/AppSettings.cs`). Новый проект включить в solution и существующую архитектурную политику (`tests/NiTorrent.Architecture.Tests/ArchitecturePolicy.cs:20`).
9. **Поставка.** Выбрать конкретный release, воспроизводимую сборку native DLL/EXE, зависимости и x64-пакет. Затем отдельно проверить остальные архитектуры и AOT/MSIX. Составить перечень лицензий выбранных бинарных зависимостей; лицензия проекта находится в `LICENSE.txt`.

## Если движок работает дочерним процессом

Предлагаемая модель: NiTorrent запускает только свой executable, с отдельным профилем и локальным IPC/RPC.
Никакой регистрации службы, автозапуска или подключения к чужому уже работающему клиенту в первоначальном объёме.
Для HTTP RPC: loopback, приватная авторизация, выбор порта, проверка готовности и версии; пароль/токен не писать в журналы.
Для собственного libtorrent-host можно оценить named pipes; транспорт пока не выбран.

Нормальное завершение: прекратить команды → сохранить состояние → штатно остановить backend → дождаться выхода в пределах бюджета.
Аварийный выход: Windows Job Object с `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`; последний handle принадлежит основному процессу, не наследуется backend; не разрешать уход дочерних процессов из job.
Документация подтверждает завершение связанных процессов при закрытии последнего handle; фактическую схему запуска и отсутствие гонки назначения необходимо подтвердить PoC ([Microsoft Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)).
Принудительная остановка не гарантирует сохранение resume; следующий старт должен уметь восстановиться/recheck.
Текущий shutdown NiTorrent уже координирует session, engine, сохранение и clean marker (`src/Modules/Torrents/Infrastructure/Torrents/CoreHostedServices.cs:42`, `:72`).

## Версии и ограничения исследования

- Официальная страница релиза libtorrent подтверждает [v2.1.3](https://github.com/arvidn/libtorrent/releases/tag/v2.1.3); справочные страницы читаются как 2.1.0. Это кандидат для проверки, не зафиксированная зависимость NiTorrent.
- Для Transmission рассмотрен тег 4.1.3: с 4.1.0 RPC поддерживает JSON-RPC 2.0 и snake_case. Не смешивать его с примерами 4.0.x; обнаруживать версию при подключении ([спецификация тега](https://github.com/transmission/transmission/blob/4.1.3/docs/rpc-spec.md)).
- Страница qBittorrent относится к 5.0+, а прочитанный manual aria2 — к 1.37.0; конкретные версии Windows-поставок ещё не выбраны.
- Граф/семантический индекс проекта недоступны на Windows; выводы проверены прямым чтением исходников. Движки не устанавливались и не запускались.

## Следующий проверяемый результат

Предлагается узкий x64 PoC libtorrent на изолированных данных, затем решение о полном адаптере.
Нативный мост должен доказать создание/остановку session, metadata .torrent/magnet, выбор файлов, статусы и получение resume.
Если нативная интеграция/поставка окажется неудобной, проверить тот же набор через собственный дочерний host или приватный Transmission.

Приёмочные сценарии для PoC:

- Один multifile torrent: предпросмотр/отмена → выбор части файлов → подтверждение → Start/Pause.
- Magnet: отмена/ошибка/повтор metadata, без раннего старта передачи содержимого.
- Pause/Delete во время подготовки: поздняя metadata не отменяет новое намерение.
- Перезапуск с восстановлением пути, выбора и состояния; переход MonoTorrent → кандидат → MonoTorrent с recheck при необходимости.
- Удаление без данных и с данными, включая запись, не подготовленную в runtime; сбой не приводит к потере чужих файлов.
- Summary/collection/peers/trackers: несколько потребителей, отписка последнего, восстановление наблюдения после ошибки; явное Unsupported для возможностей, не включённых в PoC.
- Обычный выход и аварийное завершение NiTorrent: не остаются процессы движка, службы и автозапуск не появляются; трей проверяется отдельно.
- Сравнение CPU/RAM/диска/времени готовности с MonoTorrent на одинаковых данных; пороги определить до измерений.

Открыто: точная причина замены MonoTorrent и ожидаемое улучшение; приоритет v2/hybrid, proxies и продвинутых tracker/peer функций.
Эти вопросы уточняют критерии выбора; они не отменяют собранные требования и рекомендацию начать с libtorrent.
