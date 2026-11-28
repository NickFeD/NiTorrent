# Текущее устройство кода

Сверено 2026-11-27. Источник — рабочее дерево, а не состояние коммита или старые workflow-документы. [Снимок до изменений](history/CURRENT_CODE_2026-11-23.md) сохранён отдельно.

## Проекты и время жизни

11 production-проектов сгруппированы в [NiTorrent.slnx](../../NiTorrent.slnx). SDK закреплён в [global.json](../../global.json): .NET 11.0.100. App, Desktop.WinUI и Updates.Windows используют Windows TFM; остальные production-проекты — `net11.0`.

| Расположение | Ответственность |
| --- | --- |
| `src/NiTorrent.App` | Program, host, выбор движка, логирование, платформенные storage-пути, согласованное завершение |
| `src/Modules/Torrents/Contracts` | ITorrentsModule, ITorrentsLifetime, ITorrentSettings, ITorrentObservations и отдельные модели данных |
| `src/Modules/Torrents/Domain` | TorrentDownload, намерения и правила переходов |
| `src/Modules/Torrents/Application` | TorrentSession, сценарии, адаптация внешнего интерфейса модуля |
| `src/Modules/Torrents/Infrastructure` | JSON-каталог, настройки, host-задачи и общий сбор наблюдений; без зависимости от конкретного адаптера движка |
| `src/Modules/Torrents/Engines/MonoTorrent` | MonoTorrent-адаптер; реализации internal, публична точка регистрации |
| `src/Modules/Desktop/Contracts` | Контракты темы, URI и сведений о приложении |
| `src/Modules/Desktop/Presentation` | ViewModel, состояние страницы, управление её наблюдением |
| `src/Modules/Desktop/WinUI` | Окна, XAML, страницы, навигация, активации, трей, платформенные UI-адаптеры |
| `src/Modules/Updates/{Contracts,Windows}` | Интерфейс обновлений и перенесённый адаптер DevWinUI; новый механизм обновления не добавлялся |
| `tests` | Два активных и три исторических тестовых проекта |

Некоторые пространства имён и имена сборок сохранены. Например, простые TorrentDownloadStatus/TorrentFileEntry имеют прежний namespace, но принадлежат Contracts. По одному namespace нельзя определять зависимость от Domain. UI получает TorrentListItem, а не живой TorrentDownload.

## Точки сборки

- [App](../../src/NiTorrent.App/App.xaml.cs): AddNiTorrentInfrastructure, явный AddMonoTorrentEngine, Desktop и Updates.
- [Torrents registration](../../src/Modules/Torrents/Infrastructure/DI/DependencyInjection.cs): состояние модуля и host-задачи.
- [MonoTorrent registration](../../src/Modules/Torrents/Engines/MonoTorrent/DependencyInjection.cs): выбранный адаптер. Headless-host должен зарегистрировать его отдельно.
- [Desktop registration](../../src/Modules/Desktop/WinUI/DependencyInjection.cs) и [Presentation registration](../../src/Modules/Desktop/Presentation/DependencyInjection.cs).

## Запуск и завершение

Program обрабатывает единственный экземпляр и перенаправление активаций. NiTorrentApplication запускает host, затем оболочку. StorageHostedService загружает настройки и каталог; TorrentSessionHostedService запускает отслеживаемый исполнитель сессии; наблюдение ожидает потребителей. Создание движка и подготовка торрентов не требуют окна. Завершение host не означает, что при старте вся коллекция уже восстановлена.

[TorrentSession](../../src/Modules/Torrents/Application/Torrents/TorrentSession.cs) сохраняет актуальное намерение, планирует подготовку и перечитывает его после длительных операций. Действия пользователя получают приоритет с защитой обычной очереди от голодания. Ошибка записи торрента изолируется; повтор относится к этой записи. Общий движок имеет ограниченный повтор старта.

Exit закрывает приём команд, отменяет startup/операции, закрывает оболочку и останавливает host в обратном порядке. Общий срок ожидания — 10 секунд; clean marker ставится только после успешной остановки и сохранения. ViewModel не запускает восстановление и не владеет временем жизни движка.

## Добавление и управление

[ITorrentsModule](../../src/Modules/Torrents/Contracts/ITorrentsModule.cs) предоставляет Preview/Add/Start/Pause/Delete/SetAll/Retry и чтение коллекции. Для `.torrent` и magnet сначала открывается окно предпросмотра, затем загружаются metadata. Magnet требует доступного движка для получения metadata. После подтверждения создаётся сохранённая запись и начинается подготовка сессией. Восстановление через новый источник остаётся будущим сценарием.

[TorrentPreviewViewModel](../../src/Modules/Desktop/Presentation/Features/Torrents/TorrentPreviewViewModel.cs) получает metadata через асинхронную `LoadCommand`; индикатор связан с `IsRunning`. Ошибка остаётся в окне с возможностью повтора. Закрытие отменяет запрос, поздний результат игнорируется. Готовое дерево сохраняет выбор файлов; подтверждение недоступно без выбранных файлов/папки или для уже добавленного торрента. Этот UI-проход не меняет повторное извлечение metadata при Add и не доказывает отсутствие библиотечного кэша на диске.

2026-11-28 исправлено отображение файлов в общем `TorrentFileTree`: конкретный `TreeItemCollection` передаётся через типизированный ItemsSource и x:Bind, включая вкладку файлов боковой панели. Обычный `List<TorrentTreeItemViewModel>`, возвращаемый CreateRootItems, не имел нужной WinRT-проекции при отключённой динамической генерации кода и вызывал `Argument 'source' is not a supported vector`. Причина воспроизведена на нативном TreeView с той же настройкой `RuntimeFeature.IsDynamicCodeSupported=false`, что и у приложения. После исправления нативный сценарий `SharedControlRootsReplaceClearAndExpand` проверил общий контрол: назначение/очистку/замену источника, обновление коллекции и загрузку дочерних узлов. Отчёт — `artifacts/file-tree-smoke/bin/x64/Debug/net11.0-windows10.0.26100.0/vector-results.txt`. Полная managed x64 Debug-сборка прошла: 0 ошибок, 2 прежних nullable-предупреждения. Все 9 тестов TorrentTreeSelectionTests и TorrentPreviewLoadingTests прошли без пропусков; TRX — `artifacts/file-tree-smoke/file-tree-regression.trx`. Полноценная публикация Native AOT этим сценарием не проверялась. Сохранено добавленное владельцем отображение выбранных файлов; прогресс и приоритеты отдельных файлов этим исправлением не добавляются.

Проверка этого изменения 2026-11-27: полная managed x64 Debug-сборка без ошибок; 76 lifecycle + 13 architecture passed, failed/skipped 0. Сохранились три nullable-предупреждения; NuGet также сообщил о недоступности источника проверки уязвимостей. Реальное окно и сетевой magnet в этом проходе не проверялись. TRX: `artifacts/preview/lifecycle.trx`, `architecture-current.trx`. Для `--no-build` архитектурных тестов использована папка `bin/Debug`, созданная сборкой решения; `bin/x64/Debug` содержала старую сборку с прежними правилами.

Проверки модели окна — [TorrentPreviewLoadingTests](../../tests/NiTorrent.Lifecycle.Tests/TorrentPreviewLoadingTests.cs):

2026-11-28 уточнены два режима общего дерева: предпросмотр содержит все файлы с чекбоксами; вкладка уже добавленного торрента — только выбранные файлы без чекбоксов. В шаблоне строки заменён поиск внешнего ElementName на явный источник привязки к TorrentFileTree: прежняя привязка оставляла чекбоксы видимыми даже при Collapsed. Нативные проверки `ReadOnlyFilesHaveNoCheckboxes`, `PreviewFilesHaveCheckboxes`, `SwitchingBackToReadOnlyHidesCheckboxes` прошли, включая раскрытые папки. `SelectedFilesQueryExcludesSkippedFilesAndReturnsDetachedCopies` подтверждает фильтрацию и независимость возвращаемых записей; вместе с регрессиями дерева и предпросмотра прошли 10 тестов (`artifacts/file-tree-smoke/file-modes.trx`).

| Requirement | Evidence |
| --- | --- |
| Ожидание через команду, выбор файлов и папки | `LoadingCommandShowsWaitingThenPreservesFileSelectionAndFolder` |
| Ошибка и повтор | `MetadataFailureStaysInWindowAndRetryLoadsPreview` |
| Отмена при закрытии | `ClosingCancelsMetadataRequestWithoutShowingError` |
| Игнорирование позднего ответа | `MetadataArrivingAfterCloseCannotPopulatePreview` |
| Объяснение дубликата и запрет подтверждения | `AlreadyAddedTorrentExplainsWhyConfirmationIsUnavailable` |

Start/Pause сначала сохраняют намерение; исполнитель применяет актуальный выбор по готовности записи. Удаление без файлов не требует подготовки менеджера. Удаление с файлами сохраняет Deleted/DeleteFiles и завершается через движок без запуска передачи; неуспешная операция остаётся доступной для повтора и перезапуска.

## Наблюдение

[ITorrentObservations](../../src/Modules/Torrents/Contracts/TorrentObservation.cs) возвращает независимый IDisposable. Области — общие скорости, коллекция, конкретный торрент, его подключённые пиры и трекеры. MonoTorrent поддерживает дополнительные `ITorrentPeersProvider` и `ITorrentTrackersProvider`; адаптер без соответствующей возможности возвращает Unsupported с объяснением.

Один сборщик обслуживает потребителей примерно раз в секунду. Последняя отписка прекращает дополнительный сбор; обязательная работа ядра продолжается. У каждого потребителя последовательная доставка и один последний ожидающий снимок. При ошибке сохраняются последние значения с Disconnected; после успешного чтения состояние восстанавливается автоматически. История новым механизмом не создаётся.

[TorrentPageObservation](../../src/Modules/Desktop/Presentation/Features/Torrents/TorrentPageObservation.cs) отключает страницу при скрытии в трей, сохраняет локальный выбор и подключает её при возврате. Трей имеет собственную подписку Summary. У текущей страницы деталей часть наполнения остаётся заглушкой: сам факт существования XAML не означает работу peers/графика/расширенных настроек.

### Пиры в панели выбранного торрента

В последующем согласованном изменении 27 ноября подключена вкладка «Пиры» боковой [TorrentDetailsPanel](../../src/Modules/Desktop/WinUI/Views/Torrents/TorrentDetailsPanel.xaml). [TorrentPeersViewModel](../../src/Modules/Desktop/Presentation/Features/Torrents/TorrentPeersViewModel.cs) владеет подпиской только при активной вкладке, выбранном торренте и видимом Desktop. Смена вкладки/торрента, скрытие панели, выгрузка страницы и уход в трей освобождают подписку. Поздний callback проверяет поколение запроса; неизменившиеся строки и выбор пира сохраняются. При возврате на вкладку последние строки остаются с сообщением об обновлении до свежего снимка.

Сборщик группирует подписчиков Peers по TorrentId и читает каждую группу один раз за проход. Подписка только на пиров не запускает GetAllAsync коллекции. Ошибка одного запроса сохраняет предыдущие данные этой группы с Disconnected и повторяется автоматически; остальные группы и коллекция продолжают обновляться. После последней отписки кэш группы удаляется, новые чтения не планируются; уже начатое может завершиться. История пиров не сохраняется.

Адаптер использует публичный `TorrentManager.GetPeersAsync()`, затем копирует значения подключённых пиров: адрес/порт, клиент, доступный процент, скорости и признаки сида, заинтересованности и ограничения передачи нам. Получение сведений не запускает торрент и не добавляет соединения. Пока handshake не дал имя клиента или bitfield, неизвестное остаётся null/«—». Пустой список, подготовка торрента, ошибка и удаление различаются. Типы MonoTorrent остаются внутри адаптера.

В этом изменении подключена именно боковая панель. Старая отдельная `TorrentDetailsPage` по-прежнему частично заглушена, в том числе её прежний список пиров; трекеры, управление пирами и история в этот этап не входят. Панель использует существующее правило видимости на широком окне.

Проверки этого изменения: полная managed x64 Debug-сборка — 0 ошибок, 2 прежних nullable-предупреждения (`TorrentTrackerItemViewModel.Key`, `PreviewTorrentContentsCommand.Source`). Lifecycle — 84 passed, architecture — 13 passed, failed/skipped 0. Счётчики и все записи TRX проверены. UI с новыми XAML-привязками скомпилирован; визуальный прогон не выполнялся. Реальное peer-соединение проверено двумя MonoTorrent-движками на loopback с отдельным временным хранилищем, без публичных трекеров/DHT.

| Requirement | Evidence |
| --- | --- |
| Общий запрос на TorrentId, без GetAll для Peers-only; остановка после отписки, отдельные копии данных | `PeerObservationTests.SharedPeerLeasesReadOnlyTheirTorrentAndStopAfterLastDisposal` |
| Независимые группы, сохранение данных при ошибке и восстановление | `PeerObservationTests.PeerFailureKeepsLastRowsWhileOtherTorrentAndCollectionContinueThenRecovers` |
| Отклонение чужого TorrentId и отмена чтения при shutdown | `PeerObservationTests.WrongTorrentResultIsRejectedAndShutdownCancelsPendingPeerRead` |
| Вкладка, смена торрента, трей, возврат и игнорирование позднего callback | `TorrentPeersPresentationTests.TabTorrentAndTrayTransitionsReleaseLeasesAndRejectLateReplies` |
| Сохранение строк/выбора, пустой список, устаревшие и Unsupported-данные | `TorrentPeersPresentationTests.UpdatesKeepRowsAndSelectionAndDistinguishEmptyStaleAndUnsupported` |
| Неизвестные значения и смысл признаков удалённого пира | `TorrentPeersPresentationTests.UnknownPeerValuesRemainUnknownAndFlagsDescribeTheRemotePeer` |
| Подготовка/отсутствие/ошибка торрента и отмена без запуска движка | `MonoTorrentPeerTests.UnpreparedMissingAndFailedTorrentsHaveExplicitPeerStatesWithoutStartingEngine` |
| Реальное локальное соединение, проекция данных и отключение | `MonoTorrentPeerTests.LoopbackPeerIsProjectedToDetachedValuesAndDisappearsAfterDisconnect` |

Команды проверки из корня (Debug по умолчанию):

```powershell
dotnet build NiTorrent.slnx --no-incremental -p:Platform=x64 -p:WindowsPackageType=None -p:PublishAot=false -p:PublishTrimmed=false -p:PublishReadyToRun=false -v minimal
dotnet test tests/NiTorrent.Lifecycle.Tests/NiTorrent.Lifecycle.Tests.csproj --no-build --logger "trx;LogFileName=lifecycle.trx" --results-directory artifacts/peers
dotnet test tests/NiTorrent.Architecture.Tests/NiTorrent.Architecture.Tests.csproj --no-build --logger "trx;LogFileName=architecture.trx" --results-directory artifacts/peers
```

Промежуточные TRX: `artifacts/peers/peers-focused.trx` (17 тестов) и `peers-engine.trx` (2 теста). Итоговые: `lifecycle.trx` (84) и `architecture.trx` (13). Из-за ограничений создания MSBuild-узла в песочнице сборка и тесты выполнялись с расширенными разрешениями.

### Трекеры в панели выбранного торрента — 2026-11-28

Подключена вкладка «Трекеры» боковой панели: адрес, группа, состояние, сообщение об ошибке/предупреждении и доступные времена обращений. Данные — отдельные неизменяемые снимки Contracts, типы MonoTorrent остаются в адаптере. [TorrentTrackersViewModel](../../src/Modules/Desktop/Presentation/Features/Torrents/TorrentTrackersViewModel.cs) наблюдает только выбранный торрент на открытой вкладке и видимом Desktop. При переключении активная подписка освобождается до подключения следующей; скрытие панели, выгрузка страницы и трей тоже снимают подписку. Поздний ответ проверяет поколение; существующие строки и выделение сохраняются при обновлении.

Сборщик группирует подробные запросы по `(Kind, TorrentId)`; общая доставка, отмена, кэш последнего значения и обработка ошибок пиров/трекеров вынесены в `InMemoryTorrentRuntimeStateSource.Details.cs`. Подписка только на трекеры не читает коллекцию и пиров. Ошибка получения одной области сохраняет её последние строки с Disconnected, остальные продолжают обновляться. Ошибка самого трекера — состояние строки, а не разрыв наблюдения всей панели. Пустой список и неподдерживаемый адаптер различаются.

Чтение `ITrackerManager.Tiers` и публичных свойств `ITracker` не вызывает announce/scrape и не запускает торрент. `TimeSpan.MaxValue` («ещё не обращались») превращается в null. Последнее обращение — библиотечный таймер, не обещание успешного announce. Следующий интервал показывается только у активного трекера группы при работающем торренте, после первого обращения и вне текущего Connecting; прочие строки/остановленный торрент получают «—». Расчёт использует интервал группы после успеха или минимальный интервал после отказа. Новое управление трекерами и отдельная старая страница деталей в это изменение не входят.

Проверка этапа: полная managed x64 Debug-сборка — 0 ошибок; прежнее nullable-предупреждение `PreviewTorrentContentsCommand.Source` и NU1900 из-за недоступности источника проверки уязвимостей. Lifecycle — 94 passed, architecture — 13 passed, failed/skipped 0; счётчики и записи итоговых TRX проверены. Адаптер проверен с настоящими Tracker/TrackerManager MonoTorrent и контролируемыми соединениями без публичного трекера. Нативный контрол WinUI прошёл проверку при `RuntimeFeature.IsDynamicCodeSupported=false`; публикация Native AOT и публичная сеть этим не подтверждены.

| Requirement | Evidence |
| --- | --- |
| Общий запрос на TorrentId, без GetAll/Peers для Trackers-only, остановка и отдельные копии | `TrackerObservationTests.SharedTrackerLeasesReadOnlyTheirTorrentAndStopAfterLastDisposal` |
| Ошибка/восстановление трекеров при работающих пирах/коллекции | `TrackerObservationTests.TrackerFailureKeepsLastRowsWhilePeersAndCollectionContinueAndRecovers` |
| Чужой TorrentId и отмена чтения при shutdown | `TrackerObservationTests.TrackerWrongTorrentIsRejectedAndShutdownCancelsPendingRead` |
| Отсутствующая возможность не запускает сбор коллекции | `TrackerObservationTests.MissingTrackerCapabilityExplainsUnsupportedWithoutReadingCollection` |
| Вкладка, смена торрента, трей и защита от поздних ответов | `TorrentTrackersPresentationTests.TrackerTabTorrentAndTrayTransitionsReleaseLeasesAndRejectLateReplies` |
| Сохранение строк/выбора, пустой/устаревший/Unsupported-результат | `TorrentTrackersPresentationTests.TrackerRowsKeepSelectionAndDistinguishEmptyStaleAndUnsupported` |
| Неизвестные времена, предупреждение, ошибка и наступивший срок | `TorrentTrackersPresentationTests.TrackerRowsPreserveUnknownTimesAndDistinguishWarningFailureAndDueTime` |
| Подготовка, отсутствие/ошибка торрента и отмена без запуска движка | `MonoTorrentTrackerTests.TrackerReadReportsUnpreparedMissingFailedAndCancellationWithoutStartingEngine` |
| Настоящие состояния MonoTorrent и отсутствие лишних announce | `MonoTorrentTrackerTests.RealMonoTorrentTrackerStateIsDetachedAndReadingNeverAnnounces` |
| Отрисовка адреса/состояния/предупреждения и освобождение lease | `TrackerViewRendersAndReleasesSubscription` (локальный UI harness) |

Артефакты: `artifacts/trackers/lifecycle.trx` (94), `architecture.trx` (13), `trackers-collection.trx` (18), `trackers-adapter-ui.trx` (5). `trackers-before.trx` — ожидаемый исходный отказ нового теста до подключения Trackers. Нативный отчёт: `artifacts/file-tree-smoke/bin/x64/Debug/net11.0-windows10.0.26100.0/vector-results.txt`. Итоговые команды:

```powershell
dotnet build NiTorrent.slnx --no-incremental -p:Platform=x64 -p:WindowsPackageType=None -p:PublishAot=false -p:PublishTrimmed=false -p:PublishReadyToRun=false -v minimal
dotnet test tests/NiTorrent.Lifecycle.Tests/NiTorrent.Lifecycle.Tests.csproj --no-build --logger "trx;LogFileName=lifecycle.trx" --results-directory artifacts/trackers
dotnet test tests/NiTorrent.Architecture.Tests/NiTorrent.Architecture.Tests.csproj --no-build --logger "trx;LogFileName=architecture.trx" --results-directory artifacts/trackers
```

## Хранение и выпуск

[JsonTorrentRepository](../../src/Modules/Torrents/Infrastructure/Torrents/JsonTorrentRepository.cs) сохраняет `Torrents/torrent_downloads.json`, в том числе намерение, выбор файлов и источник. TorrentBytes остаются Base64; формат и расположение данных не мигрировали. Записи каталога/настроек используют временный файл и замену; неудачная обычная запись оставляет данные в памяти для следующей попытки. Финальный flush должен сообщить о сбое. Не считать это гарантией отсутствия потерь при аварийном завершении.

Семантика Apply пока не является транзакцией записи и применения: настройки/Current обновляются до применения к движку, автоматического отката нет. Подробности и вопросы — [OBSERVATIONS](OBSERVATIONS.md), [QUESTIONS](QUESTIONS.md).

Все тестовые проекты находятся в [tests](../../tests). После подключения трекеров активные Lifecycle и Architecture дают 94 + 13 тестов в последнем Debug-прогоне; три проекта прежней модели не активированы. [Architecture workflow](../../.github/workflows/architecture.yml) проверяет PR, [release workflow](../../.github/workflows/release.yml) зависит от успешной проверки. Удалённый запуск CI и required checks ветки не настраивались в этой сессии.

Точные результаты, команды и ограничения — [отчёт первого этапа](MODULAR_MONOLITH_IMPLEMENTED_2026-11-27.md).
