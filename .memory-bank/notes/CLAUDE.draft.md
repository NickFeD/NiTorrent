# NiTorrent

Windows-клиент BitTorrent на C#/.NET 11 и WinUI. SDK 11.0.100 закреплён в global.json;
пакеты управляются через NuGet. Точка входа в документацию — README.md.

## Commands

Managed x64-проверка на Windows с установленными .NET SDK и Windows SDK:

```powershell
dotnet build NiTorrent.slnx -p:Platform=x64 -p:WindowsPackageType=None -p:PublishAot=false -p:PublishTrimmed=false -p:PublishReadyToRun=false -v minimal
dotnet test NiTorrent.slnx --no-build --no-restore -p:Platform=x64 -p:WindowsPackageType=None -p:PublishAot=false -p:PublishTrimmed=false -p:PublishReadyToRun=false --logger trx --results-directory artifacts/verification -v minimal
```

Тестовую команду выполнять после успешной сборки с теми же свойствами.
Эти команды не подтверждают AOT/MSIX или x86/ARM64.

## Stack & conventions

- Существующие изменения рабочего дерева сохранять; результаты прошлых прогонов
  в документации не считать проверкой новых изменений.
- Активны NiTorrent.Lifecycle.Tests и NiTorrent.Architecture.Tests: xUnit/VSTest.
  Три исторических тестовых проекта сохранены как файлы решения.
- Сведения о текущем коде: docs/analysis/CURRENT_CODE.md; термины — GLOSSARY.md;
  статус документации — docs/DOCUMENTATION_STATUS.md; стиль — .editorconfig.
- Карта кода: .memory-bank/codebase/{STACK,ARCHITECTURE,CONVENTIONS,CONCERNS}.md.

## Architecture

- src/NiTorrent.App — composition root, host, логирование, startup/shutdown.
- src/Modules/Torrents — Contracts, Domain, Application, Infrastructure,
  Engines/MonoTorrent; движок регистрируется явно в composition root.
- src/Modules/Desktop — Contracts, Presentation (ViewModel), WinUI (XAML/окна).
- src/Modules/Updates — Contracts и Windows.
- UI получает контракты модуля; namespace сам по себе не доказывает зависимость от Domain.

## Project rules

Базовые правила: .memory-bank/RULES.md. Для конкретных задач выбирать установленные
навыки из C:/Users/NickFeD/.agents/skills; для C#/.NET — соответствующий dotnet-навык.
Применение навыков кратко объявлять. Явные инструкции пользователя имеют приоритет.

## Memory Bank

- Перед работой загружать .memory-bank/status.md и checklist.md через /mb start.
- Для работы по плану: /mb plan → /mb work → /mb verify → /mb done.
- /mb verify обязателен перед /mb done, если работа следовала плану или спецификации.
- Основные файлы: status.md, checklist.md, roadmap.md, progress.md, plans/.
- Если есть параллельные сессии и COORDINATION.md, читать доску через mb-coord.sh active.
- codebase/ можно заполнить через /mb map; профили правил — через /mb profile init.
