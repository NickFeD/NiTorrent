# NiTorrent — Статус
<!-- status.md = the CURRENT state only. Everything historical (dated sections,
     archives, closed backlogs) belongs in progress.md and is moved there
     VERBATIM by mb-status-rotate.sh — nothing is ever deleted (AGR-043).
     Hard cap: 60 lines, enforced by mb-core-cap.sh check|fix and the Stop hook
     mb-core-cap-guard.sh (MB_CORE_CAP=off disables). -->



**Текущая фаза:** существующий проект; Memory Bank и карта кода созданы.
**Фокус:** для следующего чата согласован встроенный libtorrent Rasterbar через нативный мост к .NET; сначала Windows x64 PoC. Реализация не начата.
**Блокеры:** для записи корневого CLAUDE.md требуется согласовать черновик.

## Контекст

- Исследование движков: research.md → reports/alternative-torrent-engines-2026-11-28.md.
- Перед реализацией читать notes/libtorrent-implementation-handoff-2026-11-28.md; игровая сеть вне объёма.

- SDK: 11.0.100 (global.json); пакеты NuGet.
- Модули: Torrents, Desktop, Updates; composition root — src/NiTorrent.App.
- В решении активны Lifecycle.Tests и Architecture.Tests (xUnit/VSTest).
- Три прежних тестовых проекта включены как файлы, не как проекты решения.
- Рабочее дерево содержит изменения UI, наблюдения пиров и тестов, сделанные до init.
- Источники: ../README.md, ../docs/analysis/CURRENT_CODE.md,
  ../docs/DOCUMENTATION_STATUS.md, ../GLOSSARY.md.
- codebase/ содержит STACK, ARCHITECTURE, CONVENTIONS и CONCERNS; карта по рабочему дереву.
- GraphRAG status недоступен в Windows Python: импорт fcntl; обычный поиск доступен.
- context --deep читает карту; основные файлы скрипт пропускает из-за Windows-путей — читать напрямую.

## Метрики

- Последняя профильная проверка: 10 passed, 0 failed/skipped; нативный WinUI подтвердил скрытие/показ чекбоксов, включая вложенные файлы. Полная managed x64 Debug-сборка прошла с 2 прежними nullable-предупреждениями; весь набор тестов в этом проходе не запускался.
- Покрытие: —
- Последний compact: —

## Active plans

<!-- mb-active-plans -->
<!-- /mb-active-plans -->


## Recently done (last 10)

<!-- mb-recent-done -->
<!-- /mb-recent-done -->


## Дорожная карта (верхний уровень)

См. [backlog.md](backlog.md) — реестр идей; решения — [adr.md](adr.md).
